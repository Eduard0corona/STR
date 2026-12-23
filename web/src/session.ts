import { useCallback, useEffect, useState } from "react";
import {
  ApiError,
  getMe,
  login as apiLogin,
  logout as apiLogout,
  setForbiddenHandler,
  setUnauthorizedHandler,
  type Me,
} from "./api";

/**
 * Quién usa el dashboard. Sin sesión, `me` es null y App muestra el inicio de sesión. Cualquier 401 de STR (sesión
 * vencida por inactividad o usuario desactivado) la deja en null.
 */
export function useSession() {
  const [me, setMe] = useState<Me | null>(null);
  const [loading, setLoading] = useState(true);
  const [expired, setExpired] = useState(false);
  // STR no contestó (caído, reiniciándose con update.sh, o sin base): no es lo mismo que no tener sesión. La cookie
  // puede seguir valiendo, así que la pantalla lo avisa y vuelve a preguntar sola.
  const [unreachable, setUnreachable] = useState(false);

  const refresh = useCallback(async () => {
    try {
      setMe(await getMe());
      setUnreachable(false);
    } catch (e) {
      const noSession = e instanceof ApiError && e.status === 401;
      if (!noSession) console.warn("No se pudo consultar la sesión", e);
      setUnreachable(!noSession);
      setMe(null);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    if (!unreachable) return;
    const timer = window.setInterval(() => void refresh(), 15_000);
    return () => window.clearInterval(timer);
  }, [unreachable, refresh]);

  useEffect(() => {
    setUnauthorizedHandler(() => {
      setMe((current) => {
        if (current) setExpired(true);
        return null;
      });
    });
    // Varias consultas pueden dar 403 a la vez: se pregunta una sola vez cada pocos segundos.
    let last = 0;
    setForbiddenHandler(() => {
      if (Date.now() - last < 5000) return;
      last = Date.now();
      void getMe()
        .then((fresh) =>
          setMe((current) =>
            current && JSON.stringify(current) === JSON.stringify(fresh) ? current : fresh,
          ),
        )
        .catch(() => {
          /* un 401 ya lo atiende su manejador */
        });
    });
    void refresh();
    return () => {
      setUnauthorizedHandler(() => {});
      setForbiddenHandler(() => {});
    };
  }, [refresh]);

  const login = useCallback(async (userName: string, password: string) => {
    const result = await apiLogin(userName, password);
    setExpired(false);
    setUnreachable(false);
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

  return { me, loading, expired, unreachable, login, logout, refresh };
}

export type Session = ReturnType<typeof useSession>;
