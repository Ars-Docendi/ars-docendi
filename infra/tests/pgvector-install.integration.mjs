// Real isolated run: a bare postgres:18-alpine gets pgvector from the deploy step, with
// no image swap and no postmaster restart. Disposable network, container and volume.
import assert from "node:assert/strict";
import { join } from "node:path";
import { spawnSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { test } from "node:test";
import { imagenPostgres } from "./imagen-postgres.mjs";

const repo = new URL("../../", import.meta.url).pathname;
const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

test(
  "pgvector se instala en un postgres:18-alpine pelado sin reinicio, no desde un PR, y sobrevive a recrear el contenedor",
  { skip: process.env.INFRA_DOCKER_TESTS !== "1", timeout: 420000 },
  async () => {
    const uid = randomBytes(6).toString("hex"),
      net = `ars-infra-test-${uid}`,
      pg = `ars-infra-pg-${uid}`,
      volume = `ars-infra-pgdata-${uid}`;
    const run = (args, options = {}) =>
      spawnSync(args[0], args.slice(1), {
        cwd: repo,
        encoding: "utf8",
        timeout: 240000,
        ...options,
      });
    const ok = (args, options) => {
      const r = run(args, options);
      assert.equal(r.status, 0, `${args.join(" ")}: ${r.stderr}`);
      return r.stdout.trim();
    };
    const env = {
      PATH: process.env.PATH,
      PGHOST: pg,
      PGPORT: "5432",
      PGUSER: "postgres",
      PGPASSWORD: "synthetic-disposable",
      RED_DATOS: net,
      CONTENEDOR_POSTGRES: pg,
      ASISTENTE_RO_PASSWORD: "synthetic-disposable",
      ASISTENTE_RO_PII_PASSWORD: "synthetic-disposable",
    };
    const provision = (ambiente) =>
      run(["bash", join(repo, "infra/scripts/provision-db.sh"), ambiente], {
        env: {
          ...env,
          APP_DB_USER: `app_${ambiente.replaceAll("-", "_")}`,
          APP_DB_PASSWORD: "synthetic-disposable",
        },
      });
    const sql = (text, base = "postgres") =>
      ok(["docker", "exec", pg, "psql", "-X", "-qtA", "-U", "postgres", "-d", base, "-c", text]);
    const disponible = () =>
      sql("SELECT count(*) FROM pg_available_extensions WHERE name = 'vector';");
    const arrancar = () =>
      ok([
        "docker",
        "run",
        "-d",
        "--name",
        pg,
        "--network",
        net,
        "-e",
        "POSTGRES_PASSWORD=synthetic-disposable",
        "-v",
        `${volume}:/var/lib/postgresql`,
        imagenPostgres,
      ]);
    const esperar = async () => {
      for (let i = 0; i < 60; i++) {
        if (run(["docker", "exec", pg, "pg_isready", "-U", "postgres"]).status === 0) {
          // The official entrypoint restarts the server once after initdb.
          await wait(1500);
          if (run(["docker", "exec", pg, "pg_isready", "-U", "postgres"]).status === 0) return;
        }
        await wait(500);
      }
      assert.fail("postgres did not become ready");
    };
    try {
      ok(["docker", "network", "create", net]);
      arrancar();
      await esperar();
      assert.equal(disponible(), "0");
      const inicio = sql("SELECT pg_postmaster_start_time();");

      // A PR environment shares the server with staging: it verifies, never installs.
      const pr = provision("pr-7");
      assert.notEqual(pr.status, 0, "pr-7 on a bare server must fail");
      assert.match(pr.stderr + pr.stdout, /ambiente de PR no lo instala/);
      assert.equal(disponible(), "0");

      assert.equal(provision("staging").status, 0);
      assert.equal(disponible(), "1");
      assert.equal(
        sql("SELECT extversion FROM pg_extension WHERE extname = 'vector';", "arsdocendi_staging"),
        "0.8.7",
      );
      assert.equal(sql("SELECT pg_postmaster_start_time();"), inicio, "no postmaster restart");
      assert.equal(
        sql("SELECT '[1,2,3]'::public.vector <-> '[1,2,4]'::public.vector;", "arsdocendi_staging"),
        "1",
      );

      // The files live in the data volume, so a recreated container still has them.
      ok(["docker", "rm", "-f", pg]);
      arrancar();
      await esperar();
      assert.equal(disponible(), "1");
      assert.equal(
        sql("SELECT '[1,2,3]'::public.vector <-> '[1,2,4]'::public.vector;", "arsdocendi_staging"),
        "1",
      );
    } finally {
      run(["docker", "rm", "-f", pg]);
      run(["docker", "volume", "rm", "-f", volume]);
      run(["docker", "network", "rm", net]);
    }
  },
);
