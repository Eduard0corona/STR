import { useState } from "react";
import ChangePassword from "./ChangePassword";
import { ROLE_LABEL } from "./format";
import type { Session } from "./session";

/** Quién está en sesión, cambiar la contraseña y salir. */
export default function UserMenu({ session }: { session: Session }) {
  const [changing, setChanging] = useState(false);
  const [done, setDone] = useState(false);
  const me = session.me!;

  return (
    <details className="user-menu">
      <summary>{me.displayName || me.userName}</summary>
      <div className="user-menu-body panel">
        <p>
          <strong>{me.userName}</strong>
          <br />
          <small className="muted">{me.roles.map((r) => ROLE_LABEL[r] ?? r).join(", ") || "Sin roles"}</small>
        </p>
        {done && <p className="msg ok">Contraseña cambiada.</p>}
        {changing ? (
          <ChangePassword
            forced={false}
            onDone={() => {
              setChanging(false);
              setDone(true);
            }}
            onCancel={() => setChanging(false)}
          />
        ) : (
          <div className="row">
            <button className="secondary" onClick={() => { setDone(false); setChanging(true); }}>
              Cambiar contraseña
            </button>
            <button onClick={() => void session.logout()}>Salir</button>
          </div>
        )}
      </div>
    </details>
  );
}
