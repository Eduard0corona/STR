import { useState, type Key, type ReactNode } from "react";
import { count } from "./format";

export type Column<T> = {
  head: string;
  cell: (row: T) => ReactNode;
  className?: string;
  /** Texto largo: en el teléfono va debajo de su etiqueta, no a un lado. */
  long?: boolean;
};

/** Cuántas tarjetas se ven en el teléfono antes de pedir las demás: 30 por panel dejarían lo de abajo muy lejos. */
const FIRST = 5;

/**
 * Una tabla que en el teléfono se vuelve tarjetas, una por renglón, con cada dato junto al nombre de su columna: así no
 * hay que desplazarla de lado. Los role van escritos porque un navegador puede dejar de anunciarla como tabla cuando sus
 * renglones ya no se muestran como tal.
 */
export default function Table<T>({ rows, rowKey, columns }: { rows: T[]; rowKey: (row: T, index: number) => Key; columns: Column<T>[] }) {
  const [all, setAll] = useState(false);
  return (
    <>
      <div className="table-wrap">
        <table role="table" className="max-sm:block">
          <thead role="rowgroup" className="max-sm:sr-only">
            <tr role="row">
              {columns.map((c) => (
                <th key={c.head} role="columnheader">{c.head}</th>
              ))}
            </tr>
          </thead>
          <tbody role="rowgroup" className="max-sm:block">
            {rows.map((row, i) => (
              <tr
                key={rowKey(row, i)}
                role="row"
                className={`max-sm:border-0 max-sm:border-t max-sm:border-solid max-sm:border-rule max-sm:py-2 ${i < FIRST || all ? "max-sm:block" : "max-sm:hidden"}`}
              >
                {columns.map((c) => {
                  const value = c.cell(row);
                  const empty = value === null || value === undefined || value === false || value === "";
                  return (
                    <td
                      key={c.head}
                      role="cell"
                      className={`max-sm:min-w-0 max-sm:max-w-none max-sm:whitespace-normal max-sm:border-0 max-sm:px-0 max-sm:py-1 ${
                        empty ? "max-sm:hidden" : c.long ? "max-sm:block" : "max-sm:flex max-sm:items-baseline max-sm:justify-between max-sm:gap-4"
                      } ${c.className ?? ""}`}
                    >
                      {/* El nombre de la columna ya lo dice el encabezado a quien usa un lector de pantalla. */}
                      <span aria-hidden="true" className="shrink-0 text-muted sm:hidden">{c.head}</span>
                      <div className={c.long ? undefined : "min-w-0 max-sm:text-right"}>{value}</div>
                    </td>
                  );
                })}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {rows.length > FIRST && (
        <button type="button" className="secondary mt-2 w-full sm:hidden" aria-expanded={all} onClick={() => setAll(!all)}>
          {all ? `Ver solo ${FIRST}` : `Ver los ${count(rows.length)}`}
        </button>
      )}
    </>
  );
}
