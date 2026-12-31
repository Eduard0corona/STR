import { useCallback, useEffect, useState } from "react";

/**
 * Cada vista dice qué roles la ven; son los mismos de las políticas de la API (Str.Api.Security.Policies). Ocultar la
 * pestaña es comodidad: quien decide es la API, que contesta 403 a quien no tiene el rol.
 */
export const VIEWS = [
  // Primera: es donde entra un dueño. Los demás roles no la ven y siguen entrando a Operación.
  { id: "resumen", label: "Resumen", roles: ["Duenos"] },
  { id: "operacion", label: "Operación", roles: ["Operador", "Supervisor", "Calidad", "Duenos", "Soporte", "Admin"] },
  { id: "trazabilidad", label: "Trazabilidad", roles: ["Supervisor", "Calidad", "Duenos", "Soporte", "Admin"] },
  { id: "tecnico", label: "Técnico", roles: ["Soporte", "Admin"] },
  { id: "simulador", label: "Simulador", roles: ["Soporte", "Admin"] },
  { id: "usuarios", label: "Usuarios", roles: ["Admin"] },
  { id: "bitacora", label: "Bitácora", roles: ["Calidad", "Duenos", "Admin"] },
  { id: "apariencia", label: "Apariencia", roles: ["Duenos"] },
] as const;

export type View = (typeof VIEWS)[number]["id"];

export const canSee = (roles: readonly string[], view: View) =>
  VIEWS.find((v) => v.id === view)!.roles.some((r) => roles.includes(r));

function fromHash(allowed: readonly View[]): View {
  const id = window.location.hash.replace(/^#\/?/, "");
  return allowed.find((v) => v === id) ?? allowed[0] ?? "operacion";
}

/**
 * La vista va en el hash (#/tecnico): se puede dejar una pantalla de planta fija en una vista, y el botón de atrás del
 * navegador o de la tablet regresa a la anterior. Una vista que el usuario no puede ver lleva a la primera que sí.
 */
export function useView(allowed: readonly View[]) {
  const key = allowed.join(",");
  const [view, setView] = useState<View>(() => fromHash(allowed));

  useEffect(() => {
    const list = key.split(",") as View[];
    const onChange = () => setView(fromHash(list));
    onChange();
    window.addEventListener("hashchange", onChange);
    return () => window.removeEventListener("hashchange", onChange);
  }, [key]);

  const go = useCallback((v: View) => {
    window.location.hash = `#/${v}`;
  }, []);

  return { view, go };
}
