import { useSyncExternalStore } from "react";
import { request } from "./api";

/** Los temas de la planta (ADR 0028). La misma lista que PlantTheme en la API; los colores están en themes.css. */
export const THEMES = [
  { id: "petroleo", name: "Petróleo", hint: "El de siempre" },
  { id: "cobalto", name: "Cobalto", hint: "Azul, claro" },
  { id: "ciruela", name: "Ciruela", hint: "Morado, claro" },
  { id: "grafito", name: "Grafito", hint: "Gris, sin color de acento" },
  { id: "noche", name: "Noche", hint: "Oscuro, para poca luz" },
  { id: "contraste", name: "Alto contraste", hint: "Para mucha luz o pantallas lejanas" },
] as const;

export type ThemeId = (typeof THEMES)[number]["id"];

const KEY = "str-theme";
const isTheme = (v: unknown): v is ThemeId => THEMES.some((t) => t.id === v);

type State = { saved: ThemeId; preview: ThemeId | null };
let state: State = { saved: "petroleo", preview: null };
const listeners = new Set<() => void>();
// Cuántas veces ha cambiado el tema guardado: una consulta que salió antes del último cambio trae el tema viejo.
let changes = 0;

function update(next: State) {
  state = next;
  document.documentElement.dataset.theme = state.preview ?? state.saved;
  listeners.forEach((l) => l());
}

/** El tema de la planta cambió: lo avisó el tiempo real, lo contestó STR o lo acaba de guardar esta persona. */
export function themeChanged(theme: unknown) {
  // Uno que este dashboard no conoce (STR ya se actualizó y la pestaña sigue abierta) no se aplica: no tiene colores.
  if (!isTheme(theme)) return;
  changes++;
  update({ ...state, saved: theme });
  try {
    localStorage.setItem(KEY, theme);
  } catch {
    /* sin almacenamiento, el tema llega con la primera consulta */
  }
}

/** Vista previa: solo en este navegador, hasta guardarla o descartarla (null). */
export const previewTheme = (theme: ThemeId | null) => update({ ...state, preview: theme });

/**
 * Pregunta el tema a STR. Si no contesta se queda el último conocido: el color no es motivo para mostrar un error. Con
 * fetch y no con request(): un 401 o 403 aquí no dice nada de la sesión.
 */
export async function refreshTheme() {
  const before = changes;
  try {
    const response = await fetch("/api/theme", { headers: { "X-STR-Background": "1" }, credentials: "same-origin" });
    if (!response.ok) return;
    const { theme } = (await response.json()) as { theme?: unknown };
    if (before === changes && theme !== state.saved) themeChanged(theme);
  } catch {
    /* STR no contesta: ya lo avisa quien consulta los datos */
  }
}

export async function saveTheme(theme: ThemeId) {
  await request<null>("/api/theme", { method: "PUT", body: { theme } });
  themeChanged(theme);
}

export function startTheme() {
  let last: string | null = null;
  try {
    last = localStorage.getItem(KEY);
  } catch {
    /* sin almacenamiento */
  }
  update({ saved: isTheme(last) ? last : "petroleo", preview: null });
  void refreshTheme();
}

const subscribe = (l: () => void) => {
  listeners.add(l);
  return () => void listeners.delete(l);
};

export const useTheme = () => useSyncExternalStore(subscribe, () => state);
