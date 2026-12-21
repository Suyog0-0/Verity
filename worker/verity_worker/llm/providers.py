"""Provider adapters: each turns (prompt, JSON schema) into raw reply text, or a classified ProviderError.

Adapters don't validate the reply and don't retry. That's the service's job, so every provider
is judged by the same rules. To add a provider, write a class with `name` and `generate()` below.
"""
from __future__ import annotations

from dataclasses import dataclass
from typing import Any, Protocol

import httpx

from .errors import ErrorKind, ProviderError, redact

# google-genai sends requests with httpx2 (a fork of httpx) whose exceptions are different classes,
# so a Gemini timeout must be caught as either kind.
try:
    import httpx2
    TIMEOUTS: tuple[type[Exception], ...] = (httpx.TimeoutException, httpx2.TimeoutException)
    TRANSPORT_ERRORS: tuple[type[Exception], ...] = (httpx.TransportError, httpx2.TransportError)
except ImportError:  # an SDK version without httpx2
    TIMEOUTS, TRANSPORT_ERRORS = (httpx.TimeoutException,), (httpx.TransportError,)


@dataclass(frozen=True)
class RawReply:
    text: str
    model_version: str  # the model the provider says actually answered
    input_tokens: int | None = None
    output_tokens: int | None = None


class Provider(Protocol):
    name: str

    async def generate(self, model: str, prompt: str, schema: dict[str, Any]) -> RawReply: ...


def _http_kind(status: int) -> ErrorKind:
    if status in (401, 403):
        return ErrorKind.AUTH
    if status == 404:
        return ErrorKind.MODEL_NOT_FOUND
    if status == 429:
        return ErrorKind.RATE_LIMITED
    if status == 504:
        return ErrorKind.TIMEOUT
    if status >= 500:
        return ErrorKind.UNAVAILABLE
    return ErrorKind.BAD_REQUEST


class GeminiProvider:
    """Google Gemini through the official google-genai SDK (async client, JSON-schema output)."""

    name = "gemini"

    def __init__(self, api_key: str | None, timeout_s: float = 30, max_output_tokens: int = 2048, client: Any = None):
        self._key, self._timeout_s, self._max_tokens = api_key, timeout_s, max_output_tokens
        self._client = client  # tests pass a fake; real use builds it on first call

    def _sdk(self):
        if self._client is None:
            from google import genai
            from google.genai import types

            # attempts=1: the SDK must not retry on its own; the service decides what happens next.
            self._client = genai.Client(api_key=self._key, http_options=types.HttpOptions(
                timeout=int(self._timeout_s * 1000), retry_options=types.HttpRetryOptions(attempts=1)))
        return self._client

    async def generate(self, model: str, prompt: str, schema: dict[str, Any]) -> RawReply:
        if not self._key:
            raise ProviderError(ErrorKind.AUTH, self.name, model, "GEMINI_API_KEY is not set")
        from google.genai import errors, types

        config = types.GenerateContentConfig(
            response_mime_type="application/json", response_json_schema=schema,
            temperature=0, max_output_tokens=self._max_tokens)
        try:
            resp = await self._sdk().aio.models.generate_content(model=model, contents=prompt, config=config)
        except errors.APIError as exc:
            message = redact(str(getattr(exc, "message", "") or ""), self._key)
            kind = _http_kind(exc.code)
            if exc.code == 400 and "api key" in message.lower():  # Gemini reports a bad key as HTTP 400
                kind = ErrorKind.AUTH
            raise ProviderError(kind, self.name, model, f"{getattr(exc, 'status', '') or ''} {message}".strip(), exc.code) from None
        except TIMEOUTS:
            raise ProviderError(ErrorKind.TIMEOUT, self.name, model, f"no reply within {self._timeout_s:g}s") from None
        except TRANSPORT_ERRORS as exc:
            raise ProviderError(ErrorKind.NETWORK, self.name, model, type(exc).__name__) from None
        if not resp.text:  # blocked, or every token spent on thinking
            reason = resp.candidates[0].finish_reason if resp.candidates else "no candidates"
            raise ProviderError(ErrorKind.INVALID_JSON, self.name, model, f"empty reply (finish reason {reason})")
        usage = resp.usage_metadata
        return RawReply(resp.text, resp.model_version or model,
                        usage.prompt_token_count if usage else None, usage.candidates_token_count if usage else None)


class OllamaProvider:
    """A local Ollama server. Only exists where OLLAMA_BASE_URL is set: a developer's machine, not the cloud."""

    name = "ollama"

    def __init__(self, base_url: str | None, timeout_s: float = 180, keep_alive: int | str = 0,
                 transport: httpx.AsyncBaseTransport | None = None):
        # keep_alive=0 unloads the ~9 GB model right after answering, so Spark gets the memory back.
        self._base_url, self._timeout_s, self._keep_alive, self._transport = base_url, timeout_s, keep_alive, transport

    async def generate(self, model: str, prompt: str, schema: dict[str, Any]) -> RawReply:
        if not self._base_url:
            raise ProviderError(ErrorKind.LOCAL_UNAVAILABLE, self.name, model, "OLLAMA_BASE_URL is not set (normal in the cloud)")
        body = {"model": model, "messages": [{"role": "user", "content": prompt}], "format": schema,
                "stream": False, "think": False, "keep_alive": self._keep_alive,
                "options": {"temperature": 0, "num_ctx": 4096}}
        try:
            async with httpx.AsyncClient(base_url=self._base_url, timeout=self._timeout_s, transport=self._transport) as http:
                r = await http.post("/api/chat", json=body)
        except httpx.TimeoutException:
            raise ProviderError(ErrorKind.TIMEOUT, self.name, model, f"no reply within {self._timeout_s:g}s") from None
        except httpx.TransportError as exc:
            raise ProviderError(ErrorKind.LOCAL_UNAVAILABLE, self.name, model, f"Ollama not reachable ({type(exc).__name__})") from None
        if r.status_code != 200:
            try:
                detail = str(r.json().get("error", ""))
            except ValueError:
                detail = ""
            raise ProviderError(_http_kind(r.status_code), self.name, model, detail, r.status_code)
        data = r.json()
        text = (data.get("message") or {}).get("content") or ""
        if not text:
            raise ProviderError(ErrorKind.INVALID_JSON, self.name, model, "empty reply")
        return RawReply(text, data.get("model", model), data.get("prompt_eval_count"), data.get("eval_count"))
