import { useState } from "react";

type CopyState = "idle" | "busy" | "copied" | "manual" | "error";

/**
 * En planta el dashboard va por http, y ahí el navegador no deja usar navigator.clipboard (pide https o localhost).
 * Por eso se intenta también con execCommand, y si tampoco se puede, se muestra el texto para copiarlo a mano.
 */
async function copyText(text: string): Promise<boolean> {
  if (window.isSecureContext && navigator.clipboard) {
    try {
      await navigator.clipboard.writeText(text);
      return true;
    } catch {
      /* se intenta con el método viejo */
    }
  }
  const area = document.createElement("textarea");
  area.value = text;
  area.setAttribute("readonly", "");
  area.style.position = "fixed";
  area.style.opacity = "0";
  document.body.appendChild(area);
  area.select();
  try {
    return document.execCommand("copy");
  } catch {
    return false;
  } finally {
    area.remove();
  }
}

/** Un texto con lo que soporte necesita para diagnosticar sin entrar al servidor. */
export function DiagnosticsPanel() {
  const [state, setState] = useState<CopyState>("idle");
  const [text, setText] = useState("");
  const [error, setError] = useState<string | null>(null);

  async function copy() {
    setState("busy");
    setError(null);
    try {
      const response = await fetch("/api/diagnostics");
      if (!response.ok) throw new Error(`STR respondió ${response.status}`);
      const body = await response.text();
      setText(body);
      setState((await copyText(body)) ? "copied" : "manual");
    } catch (e) {
      setError(e instanceof Error ? e.message : "No se pudo armar el diagnóstico");
      setState("error");
    }
  }

  return (
    <section className="panel">
      <h2>Diagnóstico para soporte</h2>
      <p className="hint">
        Junta en un texto la salud, lo que STR registró del Sizer, hasta dónde va la recuperación, los eventos sin
        procesar y la configuración, sin contraseñas. Pégalo en el correo o en el chat de soporte.
      </p>
      <div className="diag-actions">
        <button onClick={() => void copy()} disabled={state === "busy"}>
          {state === "busy" ? "Armando…" : "Copiar diagnóstico"}
        </button>
        <a href="/api/diagnostics?download=true" download>Descargar como .txt</a>
      </div>
      {state === "copied" && <p className="msg ok" role="status">Copiado. Ya puedes pegarlo.</p>}
      {state === "error" && <p className="msg bad" role="alert">No se pudo armar el diagnóstico: {error}</p>}
      {state === "manual" && (
        <>
          <p className="msg warn" role="status">El navegador no dejó copiarlo solo: selecciona el texto y cópialo.</p>
          <textarea className="diag-text" readOnly value={text} rows={12} onFocus={(e) => e.currentTarget.select()} />
        </>
      )}
    </section>
  );
}
