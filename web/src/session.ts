import { useCallback, useEffect, useState } from "react";
import { ApiError, getMe, login as apiLogin, logout as apiLogout, setUnauthorizedHandler, type Me } from "./api";

/**
 * Quién usa el dashboard. Sin sesión, `me` es null y App muestra el inicio de sesión. Cualquier 401 de STR (sesión
 * vencida por inactividad o usuario desactivado) la deja en null.
 */
export function useSession() {
  const [me, setMe] = useState<Me | null>(null);
  const [loading, setLoading] = useState(true);
  const [expired, setExpired] = useState(false);

  const refresh = useCallback(async () => {
    try {
      setMe(await getMe());
    } catch (e) {
      // Sin sesión es lo normal al abrir; otro error (STR caído) también deja la pantalla de inicio, que lo dice.
      if (!(e instanceof ApiError && e.status === 401)) console.warn("No se pudo consultar la sesión", e);
      setMe(null);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    setUnauthorizedHandler(() => {
      setMe((current) => {
        if (current) setExpired(true);
        return null;
      });
    });
    void refresh();
    return () => setUnauthorizedHandler(() => {});
  }, [refresh]);

  const login = useCallback(async (userName: string, password: string) => {
    const result = await apiLogin(userName, password);
    setExpired(false);
    setMe(result);
  }, []);

  const logout = useCallback(async () => {
    try {
      await apiLogout();
    } finally {
      setExpired(false);
      setMe(null);
    }
  }, []);

  return { me, loading, expired, login, logout, refresh };
}

export type Session = ReturnType<typeof useSession>;
