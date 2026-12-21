# Verity sandbox image: Java 21 + Python 3.12 + PySpark 4.1.4 + GX 1.25.0.
# Base pinned by its multi-arch index digest (arm64 + amd64). Bump deliberately, in its own commit.
FROM eclipse-temurin:21-jre-noble@sha256:24993b031606539deb2743c4623a63285995177fcabbf8f99378a241dddab5f7

RUN apt-get update \
 && apt-get install -y --no-install-recommends python3.12 python3.12-venv \
 && rm -rf /var/lib/apt/lists/*

COPY requirements.lock /tmp/requirements.lock
RUN python3.12 -m venv /opt/venv \
 && /opt/venv/bin/pip install --no-cache-dir --require-hashes -r /tmp/requirements.lock \
 && rm /tmp/requirements.lock

COPY spark-defaults.conf /opt/spark-conf/spark-defaults.conf

RUN useradd --uid 10001 --no-create-home --shell /usr/sbin/nologin sandbox

# HOME points at /tmp because the root filesystem is mounted read-only at run time.
# With --network none the container cannot resolve its own hostname, so Spark binds to loopback.
ENV PATH=/opt/venv/bin:$PATH \
    SPARK_LOCAL_IP=127.0.0.1 \
    SPARK_LOCAL_HOSTNAME=localhost \
    SPARK_CONF_DIR=/opt/spark-conf \
    PYSPARK_PYTHON=/opt/venv/bin/python \
    HOME=/tmp \
    PYTHONDONTWRITEBYTECODE=1

USER 10001:10001
WORKDIR /tmp
