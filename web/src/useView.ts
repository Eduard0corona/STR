import { useCallback, useEffect, useState } from "react";

export const VIEWS = [
  { id: "operacion", label: "Operación" },
  { id: "trazabilidad", label: "Trazabilidad" },
  { id: "tecnico", label: "Técnico" },
  { id: "simulador", label: "Simulador" },
] as const;

export type View = (typeof VIEWS)[number]["id"];

function fromHash(): View {
  const id = window.location.hash.replace(/^#\/?/, "");
  return VIEWS.find((v) => v.id === id)?.id ?? "operacion";
}

/**
 * La vista va en el hash (#/tecnico): se puede dejar una pantalla de planta fija en una vista, y el botón de atrás del
 * navegador o de la tablet regresa a la anterior.
 */
export function useView() {
  const [view, setView] = useState<View>(fromHash);

  useEffect(() => {
    const onChange = () => setView(fromHash());
    window.addEventListener("hashchange", onChange);
    return () => window.removeEventListener("hashchange", onChange);
  }, []);

  const go = useCallback((v: View) => {
    window.location.hash = `#/${v}`;
  }, []);

  return { view, go };
}
