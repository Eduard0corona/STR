import { useCallback, useEffect, useRef, useState } from "react";
import { getStatus, type SystemStatus } from "./api";

// La salud se lee de la base de STR y de lo que STR registró de sus llamadas: pedirla seguido no le pega al Sizer.
// Se refresca sola mientras la pestaña está a la vista, porque una falla no siempre genera un aviso de SignalR.
const POLL_MS = 15000;

/**
 * Estado de STR para la vista Técnico y la insignia de su pestaña. `refreshKey` lo vuelve a pedir en cada cambio, y
 * `refresh` en cuanto el técnico cambia algo que se ve en él (quitar una estación del latido).
 */
export function useStatus(refreshKey: unknown, enabled = true) {
  const [status, setStatus] = useState<SystemStatus | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [tick, setTick] = useState(0);
  // Solo cuenta la respuesta de la consulta más reciente.
  const latest = useRef(0);

  // Lo que la piden es su propio reloj o un cambio del overview, no la persona: no cuenta como uso de la sesión.
  useEffect(() => {
    if (!enabled) return;
    const timer = window.setInterval(() => {
      if (document.visibilityState === "visible") setTick((t) => t + 1);
    }, POLL_MS);
    return () => window.clearInterval(timer);
  }, [enabled]);

  useEffect(() => {
    if (!enabled) return;
    const id = ++latest.current;
    getStatus(true)
      .then((result) => {
        if (id !== latest.current) return;
        setStatus(result);
        setError(null);
      })
      .catch((e: unknown) => {
        if (id !== latest.current) return;
        // Sin respuesta no se muestra el último estado bueno: con la API caída, STR saldría «bien».
        setStatus(null);
        setError(e instanceof Error ? e.message : "No se pudo consultar el estado de STR");
      });
  }, [refreshKey, tick, enabled]);

  const refresh = useCallback(() => setTick((t) => t + 1), []);

  return { status, error, refresh };
}
