import { useCallback, useEffect, useState, type FormEvent } from "react";
import {
  ApiError,
  SCREEN_VIEWS,
  createDevice,
  listDevices,
  registerThisBrowser,
  revokeDevice,
  type DeviceRow,
  type ScreenView,
} from "./api";
import { when } from "./format";

const messageOf = (e: unknown) =>
  e instanceof ApiError && e.errors.length > 0 ? e.errors.join(" ") : e instanceof Error ? e.message : "No se pudo completar";

const viewsLabel = (views: ScreenView[]) =>
  views.map((v) => SCREEN_VIEWS.find((s) => s.id === v)?.label ?? v).join(" y ");

/**
 * Las pantallas de la planta (ADR 0024): una PC o un monitor de la línea que muestra Operación o la salud sin que nadie
 * inicie sesión. Se dan de alta aquí y se registran desde el navegador de esa PC.
 */
export default function Devices({ onRegistered }: { onRegistered: () => void }) {
  const [devices, setDevices] = useState<DeviceRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [name, setName] = useState("");
  const [views, setViews] = useState<ScreenView[]>(["operacion"]);

  const load = useCallback(async () => {
    try {
      setDevices(await listDevices());
      setError(null);
    } catch (e) {
      setError(messageOf(e));
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  async function run(action: () => Promise<unknown>, done: string | null) {
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      await action();
      if (done) setNotice(done);
      await load();
    } catch (e) {
      setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }

  const create = (e: FormEvent) => {
    e.preventDefault();
    const trimmed = name.trim();
    void run(async () => {
      await createDevice(trimmed, views);
      setName("");
    }, `Pantalla «${trimmed}» dada de alta. Regístrala desde el navegador de esa PC.`);
  };

  const registerHere = (d: DeviceRow) => {
    const ok = window.confirm(
      `Este navegador quedará como la pantalla «${d.name}» y se cerrará tu sesión de administrador en él. ` +
        "Hazlo en la PC de la planta, no en la tuya. ¿Seguir?",
    );
    if (!ok) return;
    void run(async () => {
      await registerThisBrowser(d.id);
      onRegistered();
    }, null);
  };

  const revoke = (d: DeviceRow) => {
    if (!window.confirm(`La pantalla «${d.name}» dejará de mostrar STR en cuanto haga su siguiente consulta. ¿Revocarla?`))
      return;
    void run(() => revokeDevice(d.id), `Pantalla «${d.name}» revocada.`);
  };

  const toggle = (v: ScreenView) =>
    setViews((current) => (current.includes(v) ? current.filter((x) => x !== v) : [...current, v]));

  return (
    <section className="panel devices">
      <h2>Pantallas de la planta</h2>
      <p className="hint">
        Una PC o un monitor de la línea que muestra Operación o la salud sin que nadie inicie sesión, y sin botones. Dala
        de alta aquí y, desde el navegador de esa PC, entra como administrador y usa «Registrar este navegador». La sesión
        de la pantalla dura 30 días; después se vuelve a registrar.
      </p>
      {error && <p className="msg bad" role="alert">{error}</p>}
      {notice && <p className="msg ok">{notice}</p>}
      {!devices ? (
        !error && <p className="hint">Cargando…</p>
      ) : devices.length === 0 ? (
        <p className="hint">Todavía no hay pantallas.</p>
      ) : (
        <ul className="device-list">
          {devices.map((d) => (
            <li key={d.id} className={d.revokedAt ? "revoked" : undefined}>
              <div>
                <b>{d.name}</b> <span className="muted">· {viewsLabel(d.views)}</span>
                <br />
                <small className="muted">
                  {d.revokedAt
                    ? `Revocada ${when(d.revokedAt)} por ${d.revokedBy}`
                    : `Alta ${when(d.createdAt)} por ${d.createdBy}`}
                </small>
              </div>
              {!d.revokedAt && (
                <div className="row">
                  <button className="secondary" disabled={busy} onClick={() => registerHere(d)}>
                    Registrar este navegador
                  </button>
                  <button className="secondary" disabled={busy} onClick={() => revoke(d)}>
                    Revocar
                  </button>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}

      <h3>Nueva pantalla</h3>
      <form className="device-form" onSubmit={create}>
        <label htmlFor="device-name">Nombre</label>
        <input
          id="device-name"
          value={name}
          maxLength={100}
          placeholder="Recepción 1"
          autoComplete="off"
          onChange={(e) => setName(e.target.value)}
        />
        <fieldset className="roles">
          <legend>Muestra</legend>
          {SCREEN_VIEWS.map((v) => (
            <label key={v.id}>
              <input type="checkbox" checked={views.includes(v.id)} onChange={() => toggle(v.id)} /> {v.label}
            </label>
          ))}
        </fieldset>
        <button disabled={busy || !name.trim() || views.length === 0}>Dar de alta</button>
      </form>
    </section>
  );
}
