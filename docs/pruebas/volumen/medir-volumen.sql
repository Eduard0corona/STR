-- Volumen de STR: cuánto ocupa la base, cuántos mensajes llegan por día y por minuto, cuánto tarda el InboxProcessor y
-- qué tablas se recorren completas. Solo lee: la sesión queda en modo de solo lectura y cualquier escritura fallaría.
-- No llama al Sizer. Se corre con psql (medir-volumen.ps1 lo hace por docker compose; en planta, con psql directo).

SET default_transaction_read_only = on;
\set ON_ERROR_STOP off
\timing on

\echo '== Base'
SELECT current_database() AS base, pg_size_pretty(pg_database_size(current_database())) AS tamano, now() AS medido;

\echo '== Tablas: tamaño total (con índices), datos e índices'
SELECT c.relname AS tabla,
       pg_size_pretty(pg_total_relation_size(c.oid)) AS total,
       pg_size_pretty(pg_relation_size(c.oid)) AS datos,
       pg_size_pretty(pg_indexes_size(c.oid)) AS indices,
       s.n_live_tup AS filas_aprox,
       s.seq_scan AS recorridos_completos,
       s.seq_tup_read AS filas_leidas_en_recorridos,
       s.idx_scan AS busquedas_por_indice
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
LEFT JOIN pg_stat_user_tables s ON s.relid = c.oid
WHERE n.nspname = 'public' AND c.relkind = 'r'
ORDER BY pg_total_relation_size(c.oid) DESC;

\echo '== Filas exactas de las tablas de trazabilidad'
SELECT (SELECT count(*) FROM inbox_messages) AS inbox,
       (SELECT count(*) FROM outbox_messages) AS outbox,
       (SELECT count(*) FROM lots) AS lotes,
       (SELECT count(*) FROM packs) AS packs,
       (SELECT count(*) FROM pack_lots) AS pack_lotes,
       (SELECT count(*) FROM inbound_bins) AS bins_entrada,
       (SELECT count(*) FROM outbound_bins) AS bins_salida;

\echo '== Inbox por origen y tipo: periodo, estado y tamaño del contenido'
SELECT source AS origen, event_type AS tipo, count(*) AS mensajes,
       min(received_at) AS primero, max(received_at) AS ultimo,
       count(*) FILTER (WHERE processed_at IS NULL AND attempts < 10) AS en_cola,
       count(*) FILTER (WHERE processed_at IS NULL AND attempts >= 10) AS abandonados,
       count(*) FILTER (WHERE attempts > 0) AS con_reintentos,
       pg_size_pretty(sum(pg_column_size(payload))) AS contenido,
       round(avg(pg_column_size(payload))) AS bytes_promedio
FROM inbox_messages
GROUP BY source, event_type
ORDER BY mensajes DESC;

\echo '== Mensajes por día y origen'
SELECT received_at::date AS dia, source AS origen, count(*) AS mensajes
FROM inbox_messages
GROUP BY 1, 2
ORDER BY 1, 2;

-- El ritmo de la línea se mide con la hora del evento en el Sizer (EventTime), no con received_at: tras una caída de
-- STR o del callback, la recuperación mete de golpe los packs atrasados y en received_at parecerían una ráfaga.
-- La expresión regular evita que un EventTime raro detenga la consulta; ese pack se cuenta con received_at.
\echo '== PackComplete: hora del evento en el Sizer contra entrada a STR (más de 1 min: casi siempre la recuperación)'
WITH packs AS (
    SELECT received_at,
           CASE WHEN payload::jsonb->>'EventTime' ~ '^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d'
                THEN (payload::jsonb->>'EventTime')::timestamptz END AS hora_evento
    FROM inbox_messages
    WHERE event_type = 'PackComplete'
)
SELECT count(*) AS packs,
       count(*) FILTER (WHERE hora_evento IS NULL) AS sin_hora_evento,
       count(*) FILTER (WHERE received_at - hora_evento > interval '1 minute') AS entraron_mas_de_1_min_despues,
       round(max(extract(epoch FROM received_at - hora_evento))::numeric, 1) AS atraso_maximo_s
FROM packs;

\echo '== PackComplete por minuto del Sizer, en los minutos en que hubo alguno'
WITH packs AS (
    SELECT received_at,
           CASE WHEN payload::jsonb->>'EventTime' ~ '^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d'
                THEN (payload::jsonb->>'EventTime')::timestamptz END AS hora_evento
    FROM inbox_messages
    WHERE event_type = 'PackComplete'
), por_minuto AS (
    SELECT date_trunc('minute', coalesce(hora_evento, received_at)) AS minuto, count(*) AS packs
    FROM packs
    GROUP BY 1
)
SELECT count(*) AS minutos,
       round(avg(packs), 1) AS promedio,
       percentile_cont(0.5) WITHIN GROUP (ORDER BY packs) AS p50,
       percentile_cont(0.95) WITHIN GROUP (ORDER BY packs) AS p95,
       max(packs) AS maximo
FROM por_minuto;

\echo '== Los 5 minutos del Sizer con más PackComplete'
WITH packs AS (
    SELECT received_at,
           CASE WHEN payload::jsonb->>'EventTime' ~ '^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d'
                THEN (payload::jsonb->>'EventTime')::timestamptz END AS hora_evento
    FROM inbox_messages
    WHERE event_type = 'PackComplete'
)
SELECT date_trunc('minute', coalesce(hora_evento, received_at)) AS minuto, count(*) AS packs
FROM packs
GROUP BY 1
ORDER BY 2 DESC
LIMIT 5;

\echo '== De recibido a procesado, en segundos'
SELECT source AS origen, event_type AS tipo, count(*) AS procesados,
       round(percentile_cont(0.5) WITHIN GROUP (ORDER BY extract(epoch FROM processed_at - received_at))::numeric, 3) AS p50,
       round(percentile_cont(0.95) WITHIN GROUP (ORDER BY extract(epoch FROM processed_at - received_at))::numeric, 3) AS p95,
       round(percentile_cont(0.99) WITHIN GROUP (ORDER BY extract(epoch FROM processed_at - received_at))::numeric, 3) AS p99,
       round(max(extract(epoch FROM processed_at - received_at))::numeric, 3) AS maximo
FROM inbox_messages
WHERE processed_at IS NOT NULL
GROUP BY source, event_type
ORDER BY procesados DESC;

\echo '== Errores más frecuentes del inbox (primeros 150 caracteres)'
SELECT left(regexp_replace(last_error, '\s+', ' ', 'g'), 150) AS error, count(*) AS mensajes
FROM inbox_messages
WHERE last_error IS NOT NULL
GROUP BY 1
ORDER BY 2 DESC
LIMIT 10;

\echo '== Envíos al ERP'
SELECT destination AS destino, count(*) AS envios,
       count(*) FILTER (WHERE processed_at IS NULL) AS pendientes,
       count(*) FILTER (WHERE attempts > 0) AS con_reintentos
FROM outbox_messages
GROUP BY destination;

\echo '== Lotes con más packs'
SELECT batch_name AS lote, count(*) AS packs
FROM pack_lots
GROUP BY batch_name
ORDER BY packs DESC
LIMIT 5;

\echo '== Corridas de STR (las 20 más recientes) y cursores de la recuperación'
SELECT started_at AS arranco, last_seen_at AS ultimo_latido, stopped_at AS se_detuvo, version
FROM service_runs
ORDER BY started_at DESC
LIMIT 20;
SELECT * FROM inbox_recovery_cursors ORDER BY source, event_type;
