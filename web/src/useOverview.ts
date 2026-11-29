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

  const refresh = useCallback(async () => {
    if (loading.current) {
      again.current = true;
      return;
    }
    loading.current = true;
    try {
      do {
        again.current = false;
        setData(await getOverview());
        setError(null);
      } while (again.current);
    } catch (e) {
      setError(e instanceof Error ? e.message : "No se pudo consultar STR");
    } finally {
      loading.current = false;
    }
  }, []);

  useEffect(() => {
    void refresh();

    const connection = new HubConnectionBuilder()
      .withUrl("/hubs/monitor")
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build();

    connection.on("changed", () => void refresh());
    connection.on("sizerEvent", () => void refresh());
    connection.on("warning", (w: { message: string }) => setWarning(w.message));
    connection.onreconnecting(() => setStatus("reconectando"));
    // Al reconectar se vuelve a pedir todo: pudo haber cambios mientras no había conexión.
    connection.onreconnected(() => {
      setStatus("conectado");
      void refresh();
    });
    connection.onclose(() => setStatus("desconectado"));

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
  }, [refresh]);

  return { status, data, error, warning, refresh, clearWarning: () => setWarning(null) };
}
