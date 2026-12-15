/**
 * La estación y el id que el PLC le dio a la lectura (contrato v1), con el que el mecatrónico la busca en su log. El id
 * no se parte en los guiones: partido, ya no se reconoce.
 */
export default function StationId({ station, requestId }: { station: string; requestId: string | null }) {
  return (
    <>
      {station}
      {requestId && (
        <>
          {" · "}
          <span className="nowrap">{requestId}</span>
        </>
      )}
    </>
  );
}
