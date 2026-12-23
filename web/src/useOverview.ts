import { useCallback, useEffect, useRef, useState } from "react";
import { HubConnectionBuilder, HubConnectionState, LogLevel } from "@microsoft/signalr";
import { getOverview, type Overview } from "./api";

export type ConnectionStatus = "conectando" | "conectado" | "reconectando" | "desconectado";

/** Estado completo desde la API; SignalR solo avisa cuándo volver a pedirlo. */
export function useOverview() {
  const [status, setStatus] = useState<ConnectionStatus>("conectando");
  const [data, setData] = useState<Overview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [warning, setWarning] = useState<string | null>(null);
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
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build();

    connection.on("changed", refreshBackground);
    connection.on("sizerEvent", refreshBackground);
    connection.on("warning", (w: { message: string }) => setWarning(w.message));
    connection.onreconnecting(() => setStatus("reconectando"));
    // Al reconectar se vuelve a pedir todo: pudo haber cambios mientras no había conexión.
    connection.onreconnected(() => {
      setStatus("conectado");
      refreshBackground();
    });
    // STR cierra la conexión cuando un administrador desactiva al usuario o le cambia los roles, y la reconexión
    // automática se rinde con un 401. Se vuelve a pedir el overview: si la sesión ya no vale, el 401 lleva al inicio de
    // sesión; si STR no contesta, queda el error y su reintento. Al desmontar (cancelled) no hace falta.
    connection.onclose(() => {
      setStatus("desconectado");
      if (!cancelled) refreshBackground();
    });

    let cancelled = false;
    connection
      .start()
      .then(() => {
        if (!cancelled) setStatus("conectado");
      })
      .catch(() => {
        if (!cancelled) setStatus("desconectado");
      });

    return () => {
      cancelled = true;
      if (connection.state !== HubConnectionState.Disconnected) void connection.stop();
    };
  }, [refresh, refreshBackground]);

  return { status, data, error, warning, refresh, refreshBackground, clearWarning: () => setWarning(null) };
}
