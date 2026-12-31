import { useCallback, useEffect, useRef, useState } from "react";
import { HubConnectionBuilder, HubConnectionState, LogLevel } from "@microsoft/signalr";
import { getOverview, type Overview } from "./api";
import { refreshTheme, themeChanged } from "./theme";

export type ConnectionStatus = "conectando" | "conectado" | "reconectando" | "desconectado";

/** Estado completo desde la API; SignalR solo avisa cuándo volver a pedirlo. */
/** Los primeros reintentos de la conexión en tiempo real; después, cada 30 s sin rendirse. */
const RECONNECT_DELAYS = [0, 2_000, 10_000];

export function useOverview() {
  const [status, setStatus] = useState<ConnectionStatus>("conectando");
  const [data, setData] = useState<Overview | null>(null);
  const [error, setError] = useState<string | null>(null);
  // Con su hora: en un monitor nadie cierra el aviso, y sin ella uno de ayer parecería de ahora.
  const [warning, setWarning] = useState<{ message: string; at: string } | null>(null);
  const loading = useRef(false);
  const again = useRef(false);

  // `background`: la pide un aviso de SignalR, no la persona, y no cuenta como uso de la sesión.
  const load = useCallback(async (background: boolean) => {
    if (loading.current) {
      again.current = true;
      return;
    }
    loading.current = true;
    try {
      do {
        again.current = false;
        setData(await getOverview(background));
        setError(null);
      } while (again.current);
    } catch (e) {
      setError(e instanceof Error ? e.message : "No se pudo consultar STR");
    } finally {
      loading.current = false;
    }
  }, []);

  const refresh = useCallback(() => load(false), [load]);
  const refreshBackground = useCallback(() => void load(true), [load]);

  // Si la consulta falló (la base cayó) y la línea está parada, no llega ningún aviso de SignalR que la vuelva a pedir.
  // Mientras haya error se reintenta sola cada 15 s, para cualquier rol: no depende de que la persona vea Técnico.
  useEffect(() => {
    if (!error) return;
    const timer = window.setInterval(refreshBackground, 15_000);
    return () => window.clearInterval(timer);
  }, [error, refreshBackground]);

  useEffect(() => {
    void refresh();

    const connection = new HubConnectionBuilder()
      .withUrl("/hubs/monitor", { headers: { "X-STR-Background": "1" } })
      // Nunca se rinde: una pantalla de la planta no tiene a nadie que la recargue, y tras una caída de más de unos 40 s
      // (actualizar STR, reiniciar el servidor) los reintentos por omisión se acababan y se quedaba congelada.
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (ctx) => RECONNECT_DELAYS[ctx.previousRetryCount] ?? 30_000 })
      .configureLogging(LogLevel.Warning)
      .build();

    // Cada evento del Sizer manda «changed» a todos; «sizerEvent», con el cuerpo del evento, solo llega a Soporte y Admin,
    // y escucharlo aquí también pediría el overview dos veces.
    connection.on("changed", refreshBackground);
    connection.on("warning", (w: { message: string }) => setWarning({ message: w.message, at: new Date().toISOString() }));
    connection.on("theme", (t: { theme: string }) => themeChanged(t.theme));
    // También se pide el overview: si la sesión ya no vale (usuario desactivado, pantalla revocada), el 401 lleva al
    // inicio de sesión, porque la reconexión ya no se rinde para avisarlo.
    connection.onreconnecting(() => {
      setStatus("reconectando");
      if (!cancelled) refreshBackground();
    });
    // Al reconectar se vuelve a pedir todo: pudo haber cambios mientras no había conexión.
    connection.onreconnected(() => {
      setStatus("conectado");
      refreshBackground();
      void refreshTheme();
    });
    // STR cierra la conexión cuando un administrador desactiva al usuario o le cambia los roles, y la reconexión
    // automática se rinde con un 401. Se vuelve a pedir el overview: si la sesión ya no vale, el 401 lleva al inicio de
    // sesión; si STR no contesta, queda el error y su reintento. Al desmontar (cancelled) no hace falta.
    connection.onclose(() => {
      setStatus("desconectado");
      if (!cancelled) refreshBackground();
    });

    let cancelled = false;
    let retry: number | undefined;
    // La reconexión automática solo cubre una conexión que ya estuvo arriba. Si STR no contesta al abrir la pantalla, se
    // vuelve a intentar cada 30 s hasta que conteste.
    const start = () =>
      connection
        .start()
        .then(() => {
          if (!cancelled) setStatus("conectado");
          // Lo que cambió entre abrir la página y conectarse no llegó como aviso.
          void refreshTheme();
        })
        .catch(() => {
          if (cancelled) return;
          setStatus("desconectado");
          refreshBackground();
          retry = window.setTimeout(() => void start(), 30_000);
        });
    void start();

    return () => {
      cancelled = true;
      window.clearTimeout(retry);
      if (connection.state !== HubConnectionState.Disconnected) void connection.stop();
    };
  }, [refresh, refreshBackground]);

  return {
    status,
    data,
    error,
    warning: warning?.message ?? null,
    warningAt: warning?.at ?? null,
    refresh,
    refreshBackground,
    clearWarning: () => setWarning(null),
  };
}
