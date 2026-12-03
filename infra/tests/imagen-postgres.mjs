// Stock PostgreSQL image, the same one the hosts run. pgvector is not in it:
// provision-db.sh installs it into the running server (asegurar_pgvector).
export const imagenPostgres = "postgres:18-alpine";

export function construirImagenPostgres() {
  return imagenPostgres;
}
