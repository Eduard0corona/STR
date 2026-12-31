import { useCallback, useEffect, useState, type FormEvent } from "react";
import { queryAudit, type AuditFilter, type AuditRow } from "./api";
import { ROLE_LABEL, fullDate } from "./format";

const ACTION_LABEL: Record<string, string> = {
  login: "Inició sesión",
  logout: "Cerró sesión",
  "login-failed": "Inicio de sesión fallido",
  locked: "Bloqueado por intentos",
  "password-changed": "Cambió su contraseña",
  "lot-registered": "Registró un lote",
  "user-created": "Creó un usuario",
  "user-roles-changed": "Cambió roles",
  "user-password-reset": "Dio contraseña temporal",
  "user-deactivated": "Desactivó un usuario",
  "user-activated": "Activó un usuario",
  "device-created": "Dio de alta una pantalla",
  "device-registered": "Registró una pantalla en un navegador",
  "device-revoked": "Revocó una pantalla",
  "theme-changed": "Cambió el tema de la planta",
  "simulator-step": "Usó el Simulador",
};

/** Lo que la bitácora guarda con su nombre interno, como se lee. Se traduce al mostrarlo: las entradas no se cambian. */
const NAMES: Record<string, Record<string, string>> = {
  "user-created": ROLE_LABEL,
  "user-roles-changed": ROLE_LABEL,
  "device-created": { operacion: "Operación", salud: "Salud" },
};
const detailOf = (r: AuditRow) => r.detail?.replace(/[A-Za-z]+/g, (word) => NAMES[r.action]?.[word] ?? word);

/** «ok», «fail» o «denied»; un paso del Simulador guarda el código HTTP que contestó STR (ADR 0026). */
function resultOf(result: string): { label: string; cls: string } {
  if (result === "ok" || /^2\d\d$/.test(result)) return { label: "Hecho", cls: "ok" };
  if (result === "denied") return { label: "Negado", cls: "bad" };
  return { label: /^\d+$/.test(result) ? `Falló (${result})` : "Falló", cls: "bad" };
}

/** Las fechas del filtro son del día local completo: «hasta el 17» incluye todo el 17. */
function dayStart(d: string) {
  return d ? new Date(`${d}T00:00:00`).toISOString() : undefined;
}
function dayEnd(d: string) {
  return d ? new Date(`${d}T23:59:59.999`).toISOString() : undefined;
}

/** La bitácora: quién hizo qué y cuándo. Solo lectura; STR no deja cambiar ni borrar entradas. */
export default function AuditLog({ active }: { active: boolean }) {
  const [user, setUser] = useState("");
  const [action, setAction] = useState("");
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [rows, setRows] = useState<AuditRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async (filter: AuditFilter) => {
    try {
      setRows(await queryAudit(filter));
      setError(null);
    } catch (e) {
      setError(e instanceof Error ? e.message : "No se pudo consultar la bitácora");
    }
  }, []);

  // Se consulta al abrir la vista, no antes: quien no la abre no la pide.
  useEffect(() => {
    if (active && rows === null) void load({});
  }, [active, rows, load]);

  function submit(e: FormEvent) {
    e.preventDefault();
    void load({ user: user.trim(), action, from: dayStart(from), to: dayEnd(to) });
  }

  return (
    <section className="panel">
      <h2>Bitácora</h2>
      <form className="row audit-filter" onSubmit={submit}>
        <label>
          Usuario <input value={user} onChange={(e) => setUser(e.target.value)} autoCapitalize="none" />
        </label>
        <label>
          Acción{" "}
          <select value={action} onChange={(e) => setAction(e.target.value)}>
            <option value="">Todas</option>
            {Object.entries(ACTION_LABEL).map(([k, v]) => (
              <option key={k} value={k}>{v}</option>
            ))}
          </select>
        </label>
        <label>
          Desde <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
        </label>
        <label>
          Hasta <input type="date" value={to} onChange={(e) => setTo(e.target.value)} />
        </label>
        <button type="submit">Buscar</button>
      </form>
      {error && <p className="msg bad" role="alert">{error}</p>}
      {rows && rows.length === 0 && <p className="hint">Nada con ese filtro.</p>}
      {rows && rows.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr><th>Hora</th><th>Usuario</th><th>Acción</th><th>Sobre</th><th>Resultado</th><th>IP</th></tr>
            </thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.id}>
                  <td>{fullDate(r.at)}</td>
                  <td>{r.userName ?? "—"}{r.device ? ` (${r.device})` : ""}</td>
                  <td>{ACTION_LABEL[r.action] ?? r.action}{r.detail ? <small className="wrap"> {detailOf(r)}</small> : null}</td>
                  <td>{r.target ?? ""}</td>
                  <td><span className={`pill ${resultOf(r.result).cls}`}>{resultOf(r.result).label}</span></td>
                  <td>{r.ip ?? ""}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {rows && rows.length >= 200 && <p className="hint">Se muestran las 200 más recientes; acota el filtro para ver más atrás.</p>}
    </section>
  );
}
