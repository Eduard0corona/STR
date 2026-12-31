import { useEffect, useState } from "react";
import { ApiError } from "./api";
import { THEMES, previewTheme, saveTheme, useTheme, type ThemeId } from "./theme";

const nameOf = (id: ThemeId) => THEMES.find((t) => t.id === id)!.name;

/** Una muestra con los colores del tema: data-theme los aplica solo dentro de la tarjeta. */
function Sample() {
  return (
    <span aria-hidden="true" className="flex flex-col gap-2 rounded-md border border-rule bg-bg p-3 text-ink">
      <span className="flex items-center justify-between gap-2">
        <b className="text-base">L-2611-A</b>
        <span className="rounded-md bg-accent px-2 py-1 text-xs font-semibold text-on-accent">Botón</span>
      </span>
      <span className="flex flex-wrap gap-1 text-xs font-medium">
        <span className="rounded-full bg-ok-soft px-2 text-ok">Validado</span>
        <span className="rounded-full bg-warn-soft px-2 text-warn">En revisión</span>
        <span className="rounded-full bg-bad-soft px-2 text-bad">Rechazado</span>
      </span>
    </span>
  );
}

/**
 * El tema de color de toda la planta (ADR 0028), solo para dueños. Elegir uno lo muestra aquí, en todo el dashboard, sin
 * cambiárselo a nadie más; guardarlo lo aplica en todas las pantallas.
 */
export default function Appearance({ active }: { active: boolean }) {
  const { saved, preview } = useTheme();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<string | null>(null);
  const chosen = preview ?? saved;
  const pending = chosen !== saved;

  // Salir de la vista, o cerrar la sesión, descarta la vista previa: si no, este navegador se quedaría con un tema que
  // la planta no tiene.
  useEffect(() => {
    if (!active) previewTheme(null);
    return () => previewTheme(null);
  }, [active]);

  function choose(theme: ThemeId) {
    setError(null);
    setDone(null);
    previewTheme(theme);
  }

  async function save() {
    setBusy(true);
    setError(null);
    try {
      await saveTheme(chosen);
      previewTheme(null);
      setDone(`Listo: toda la planta usa ${nameOf(chosen)}.`);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "STR no contesta: el tema no se guardó. Vuelve a intentarlo.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="panel">
      <h2>Tema de la planta</h2>
      <p className="hint">
        Los colores del dashboard para todos los usuarios, los monitores de la línea y el inicio de sesión. Verde, ámbar y
        rojo quieren decir lo mismo en todos los temas.
      </p>

      <fieldset className="m-0 mt-4 grid grid-cols-1 gap-3 border-0 p-0 sm:grid-cols-2 lg:grid-cols-3" disabled={busy}>
        <legend className="sr-only">Tema</legend>
        {THEMES.map((t) => (
          <label
            key={t.id}
            data-theme={t.id}
            className={`flex cursor-pointer flex-col gap-3 rounded-lg border-2 bg-surface p-3 text-ink has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-accent ${
              t.id === chosen ? "border-accent" : "border-rule"
            }`}
          >
            <span className="flex min-h-11 items-start gap-2">
              <input
                type="radio"
                name="theme"
                className="m-0 mt-1 min-h-0 w-auto outline-none"
                checked={t.id === chosen}
                onChange={() => choose(t.id)}
              />
              <span className="flex flex-1 flex-col">
                <b>{t.name}</b>
                <small>{t.hint}</small>
              </span>
              {t.id === saved && <span className="pill">En uso</span>}
            </span>
            <Sample />
          </label>
        ))}
      </fieldset>

      {/* Fija abajo: en el teléfono las tarjetas no caben en una pantalla y el botón quedaría fuera de la vista. */}
      <div className="sticky bottom-0 mt-4 flex flex-wrap items-center gap-3 border-0 border-t border-solid border-rule bg-surface py-3">
        <span className="flex-1 basis-60" role="status">
          {pending ? (
            <>
              Estás viendo <b>{nameOf(chosen)}</b>. Nadie más lo ve todavía.
            </>
          ) : (
            (done ?? `La planta usa ${nameOf(saved)}. Elige otro para verlo antes de aplicarlo.`)
          )}
        </span>
        {pending && (
          <>
            <button type="button" className="secondary" disabled={busy} onClick={() => choose(saved)}>
              Descartar
            </button>
            <button type="button" disabled={busy} onClick={() => void save()}>
              {busy ? "Aplicando…" : "Aplicar a toda la planta"}
            </button>
          </>
        )}
      </div>
      {error && (
        <p className="msg bad" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
