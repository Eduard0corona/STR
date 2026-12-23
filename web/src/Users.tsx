import { useCallback, useEffect, useState, type FormEvent } from "react";
import {
  ApiError,
  ROLES,
  createUser,
  listUsers,
  resetUserPassword,
  setUserActive,
  setUserRoles,
  type UserRow,
} from "./api";
import { fullDate } from "./format";

export const ROLE_LABEL: Record<string, string> = {
  Operador: "Operador",
  Supervisor: "Supervisor",
  Calidad: "Calidad",
  Duenos: "Dueños",
  Soporte: "Soporte",
  Admin: "Administrador",
};

const messageOf = (e: unknown) =>
  e instanceof ApiError && e.errors.length > 0 ? e.errors.join(" ") : e instanceof Error ? e.message : "No se pudo completar";

function RolePicker({ value, onChange }: { value: string[]; onChange: (roles: string[]) => void }) {
  return (
    <fieldset className="roles">
      <legend>Roles</legend>
      {ROLES.map((r) => (
        <label key={r}>
          <input
            type="checkbox"
            checked={value.includes(r)}
            onChange={(e) => onChange(e.target.checked ? [...value, r] : value.filter((x) => x !== r))}
          />
          {ROLE_LABEL[r]}
        </label>
      ))}
    </fieldset>
  );
}

function NewUser({ onCreated }: { onCreated: (userName: string) => void }) {
  const [userName, setUserName] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [roles, setRoles] = useState<string[]>(["Operador"]);
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await createUser({ userName: userName.trim(), displayName: displayName.trim(), roles, temporaryPassword: password });
      onCreated(userName.trim());
      setUserName("");
      setDisplayName("");
      setPassword("");
      setRoles(["Operador"]);
    } catch (err) {
      setError(messageOf(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="stack" onSubmit={(e) => void submit(e)}>
      <label>
        Usuario
        <input required maxLength={256} autoCapitalize="none" spellCheck={false} value={userName} onChange={(e) => setUserName(e.target.value)} />
      </label>
      <label>
        Nombre
        <input maxLength={100} value={displayName} onChange={(e) => setDisplayName(e.target.value)} placeholder="Como se muestra" />
      </label>
      <RolePicker value={roles} onChange={setRoles} />
      <label>
        Contraseña temporal
        <input required minLength={12} autoComplete="off" value={password} onChange={(e) => setPassword(e.target.value)} />
      </label>
      <p className="hint">Dásela en persona. Al entrar por primera vez, STR le pide cambiarla.</p>
      {error && <p className="msg bad" role="alert">{error}</p>}
      <div className="row">
        <button type="submit" disabled={busy}>{busy ? "Creando…" : "Crear usuario"}</button>
      </div>
    </form>
  );
}

type Editing = { id: number; kind: "roles"; roles: string[] } | { id: number; kind: "password"; password: string };

/** Administración de usuarios. No se borra a nadie: se desactiva, y la bitácora conserva lo que hizo. */
export default function Users({ me }: { me: string }) {
  const [users, setUsers] = useState<UserRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [editing, setEditing] = useState<Editing | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    try {
      setUsers(await listUsers());
      setError(null);
    } catch (e) {
      setError(messageOf(e));
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  async function run(action: () => Promise<unknown>, done: string) {
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      await action();
      setEditing(null);
      setNotice(done);
      await load();
    } catch (e) {
      setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="grid">
      <section className="panel">
        <h2>Usuarios</h2>
        {error && <p className="msg bad" role="alert">{error}</p>}
        {notice && <p className="msg ok">{notice}</p>}
        {!users ? (
          !error && <p className="hint">Cargando…</p>
        ) : (
          <ul className="user-list">
            {users.map((u) => (
              <li key={u.id} className={u.isActive ? "" : "inactive"}>
                <div className="user-head">
                  <strong>{u.displayName}</strong> <small className="muted">{u.userName}</small>
                  {!u.isActive && <span className="pill">Desactivado</span>}
                  {u.lockedUntil && <span className="pill warn">Bloqueado hasta {fullDate(u.lockedUntil)}</span>}
                </div>
                <div className="hint">
                  {u.roles.map((r) => ROLE_LABEL[r] ?? r).join(", ") || "Sin roles"}
                  {u.hasPin ? " · con PIN" : ""}
                </div>

                {editing?.id === u.id && editing.kind === "roles" && (
                  <form
                    className="stack"
                    onSubmit={(e) => {
                      e.preventDefault();
                      void run(() => setUserRoles(u.id, editing.roles), `Roles de ${u.userName} guardados.`);
                    }}
                  >
                    <RolePicker value={editing.roles} onChange={(roles) => setEditing({ ...editing, roles })} />
                    <div className="row">
                      <button type="submit" disabled={busy}>Guardar roles</button>
                      <button type="button" className="secondary" onClick={() => setEditing(null)}>Cancelar</button>
                    </div>
                  </form>
                )}
                {editing?.id === u.id && editing.kind === "password" && (
                  <form
                    className="stack"
                    onSubmit={(e) => {
                      e.preventDefault();
                      void run(
                        () => resetUserPassword(u.id, editing.password),
                        `${u.userName} tiene una contraseña temporal nueva; la cambiará al entrar.`,
                      );
                    }}
                  >
                    <label>
                      Contraseña temporal
                      <input
                        required
                        minLength={12}
                        autoComplete="off"
                        value={editing.password}
                        onChange={(e) => setEditing({ ...editing, password: e.target.value })}
                      />
                    </label>
                    <div className="row">
                      <button type="submit" disabled={busy}>Guardar</button>
                      <button type="button" className="secondary" onClick={() => setEditing(null)}>Cancelar</button>
                    </div>
                  </form>
                )}

                {editing?.id !== u.id && (
                  <div className="row">
                    <button className="secondary" disabled={busy} onClick={() => setEditing({ id: u.id, kind: "roles", roles: u.roles })}>
                      Roles
                    </button>
                    <button className="secondary" disabled={busy} onClick={() => setEditing({ id: u.id, kind: "password", password: "" })}>
                      Contraseña temporal
                    </button>
                    {u.isActive ? (
                      <button
                        className="secondary"
                        disabled={busy || u.userName === me}
                        title={u.userName === me ? "No puedes desactivarte a ti mismo" : undefined}
                        onClick={() => {
                          if (window.confirm(`¿Desactivar a ${u.userName}? Su sesión se cierra y ya no podrá entrar.`))
                            void run(() => setUserActive(u.id, false), `${u.userName} desactivado.`);
                        }}
                      >
                        Desactivar
                      </button>
                    ) : (
                      <button className="secondary" disabled={busy} onClick={() => void run(() => setUserActive(u.id, true), `${u.userName} activado.`)}>
                        Activar
                      </button>
                    )}
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
      </section>
      <section className="panel">
        <h2>Nuevo usuario</h2>
        <NewUser
          onCreated={(name) => {
            setNotice(`${name} creado.`);
            void load();
          }}
        />
      </section>
    </div>
  );
}
