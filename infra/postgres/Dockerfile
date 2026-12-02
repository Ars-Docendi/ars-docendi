# PostgreSQL 18 on Alpine plus pgvector, compiled from source.
#
# Same base family as the image every host already runs (musl), so swapping the
# image over an existing volume needs no dump and restore. See design D5 of the
# asistente-centro-de-ayuda change and infra/README.md section 2.
#
# The base is pinned by the digest of the multi-arch index published for
# postgres:18-alpine (resolved with `docker buildx imagetools inspect`). To move
# to a newer PostgreSQL 18 patch release, resolve a new digest and rebuild;
# the tag alone is deliberately not trusted.
FROM postgres:18-alpine@sha256:0115267ab5a509022df9319c77be365cef335adb71556c75f60f5360ee247e71

ARG PGVECTOR_VERSION=v0.8.7
# Commit that the pgvector tag must resolve to. A moved or replaced tag fails the build.
ARG PGVECTOR_COMMIT=f37c13f68b57d2c3472b2214fbcff699d6d34876

# OPTFLAGS="" drops -march=native, so an image built on a CI runner runs on any
# x86-64 host. with_llvm=no skips the JIT bitcode: an exact scan over a few
# hundred rows never reaches the JIT cost thresholds.
RUN set -eux; \
    apk add --no-cache --virtual .build-deps build-base git; \
    git clone --branch "${PGVECTOR_VERSION}" --depth 1 https://github.com/pgvector/pgvector.git /tmp/pgvector; \
    cd /tmp/pgvector; \
    test "$(git rev-parse HEAD)" = "${PGVECTOR_COMMIT}"; \
    make OPTFLAGS="" with_llvm=no; \
    make install with_llvm=no; \
    cd /; \
    rm -rf /tmp/pgvector; \
    apk del .build-deps
