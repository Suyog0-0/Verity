# The three workers share this image. Build it through compose.yaml, from the repository root.
FROM python:3.12-slim-bookworm
# Only the prepare worker uses the Docker client, to start its locked-down containers.
COPY --from=docker:29-cli /usr/local/bin/docker /usr/local/bin/docker
WORKDIR /app
COPY worker/pyproject.toml worker/uv.lock ./
# uv is lent to this one step, so it isn't part of the image.
RUN --mount=from=ghcr.io/astral-sh/uv:0.14.0,source=/uv,target=/usr/local/bin/uv UV_PYTHON_PREFERENCE=only-system uv sync --locked --no-dev --no-cache
COPY worker/rules rules
COPY worker/verity_worker verity_worker
# VERITY_WORKER_DB names this file, so the database's certificate is checked in full.
COPY supabase/prod-ca-2021.crt .
ENV PATH=/app/.venv/bin:$PATH HOME=/tmp PYTHONUNBUFFERED=1 PYTHONDONTWRITEBYTECODE=1
# The same user as in the sandbox: on Linux only that user may delete the folders a sandbox job leaves behind.
USER 10001:10001
