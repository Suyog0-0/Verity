"""The one place Verity talks to AI models.

    service = ModelService.from_env()
    result = await service.generate(prompt, MySchema)   # result.data is a validated MySchema

The chain comes from MODEL_CHAIN, in order, e.g. "gemini-helium,gemini-3.8-flash,ollama:mimo-v2.6:9b".
Entries without a prefix are Gemini models; "ollama:" entries run on a local Ollama server.

Rules, so cost and time stay bounded (strict $0 budget):
- Each model gets one call. Only a reply that fails JSON or schema validation earns ONE corrective
  call on the same model; overload, rate limits and timeouts move straight to the next model.
- A rejected API key skips that provider's other models (they share the key).
- At most 2 calls per chain entry, no loops back. If nothing works: AllModelsUnavailable.
- Bugs in our own code (anything that isn't a ProviderError) are raised, not hidden by fallback.
"""
from __future__ import annotations

import json
import logging
import os
import time
from dataclasses import dataclass
from typing import Generic, Mapping, TypeVar

from pydantic import BaseModel, ValidationError

from .errors import OUTPUT_ERRORS, AllModelsUnavailable, ErrorKind, ProviderError
from .providers import GeminiProvider, OllamaProvider, Provider

log = logging.getLogger("verity.llm")
T = TypeVar("T", bound=BaseModel)
MAX_CALLS_PER_MODEL = 2  # the first call plus at most one corrective call


@dataclass(frozen=True)
class Attempt:
    provider: str
    model: str
    outcome: str  # "ok", "skipped" or an ErrorKind value
    status: int | None = None
    duration_ms: int = 0
    corrective: bool = False  # True for the second, corrective call


@dataclass(frozen=True)
class ModelResult(Generic[T]):
    data: T  # the validated answer
    provider: str
    model: str  # the model the provider says answered (may carry a version suffix)
    requested_model: str  # the MODEL_CHAIN entry that produced it
    attempts: tuple[Attempt, ...]
    input_tokens: int | None = None
    output_tokens: int | None = None

    @property
    def fallback_used(self) -> bool:
        first = self.attempts[0]
        return (first.provider, first.model) != (self.provider, self.requested_model)

    @property
    def calls(self) -> int:
        return sum(1 for a in self.attempts if a.outcome != "skipped")


def parse_chain(text: str) -> list[tuple[str, str]]:
    entries = []
    for item in (part.strip() for part in text.split(",")):
        if not item:
            continue
        provider, _, model = item.partition(":") if item.startswith("ollama:") else ("gemini", "", item)
        if not model:
            raise ValueError(f"MODEL_CHAIN entry {item!r} has no model name")
        entries.append((provider, model))
    if not entries:
        raise ValueError("MODEL_CHAIN is empty")
    return entries


def validate(text: str, schema: type[T], provider: str, model: str) -> T:
    """Parse and validate a reply. HTTP 200 proves nothing; only this does."""
    try:
        obj = json.loads(text)
    except ValueError:
        raise ProviderError(ErrorKind.INVALID_JSON, provider, model, "reply is not valid JSON") from None
    try:
        return schema.model_validate(obj)
    except ValidationError as exc:
        # include_input=False: the model's text is never copied into errors or logs
        problems = "; ".join(f"{'.'.join(map(str, e['loc'])) or 'root'}: {e['msg']}"
                             for e in exc.errors(include_input=False, include_url=False)[:3])
        raise ProviderError(ErrorKind.SCHEMA_INVALID, provider, model, problems) from None


def corrective_prompt(prompt: str, problem: str) -> str:
    return (f"{prompt}\n\nYour previous reply was rejected ({problem}). "
            "Reply again with only a JSON object that matches the schema exactly.")


class ModelService:
    def __init__(self, chain: list[tuple[str, str]], providers: Mapping[str, Provider]):
        unknown = {p for p, _ in chain} - set(providers)
        if unknown:
            raise ValueError(f"no adapter for provider(s): {sorted(unknown)}")
        self.chain, self.providers = list(chain), dict(providers)

    @classmethod
    def from_env(cls, env: Mapping[str, str] | None = None) -> "ModelService":
        """Build from the process environment (the worker loads .env at startup; this never reads files)."""
        env = os.environ if env is None else env
        if not env.get("MODEL_CHAIN"):
            raise ValueError("MODEL_CHAIN is not set")
        return cls(parse_chain(env["MODEL_CHAIN"]), {
            "gemini": GeminiProvider(env.get("GEMINI_API_KEY") or None),
            "ollama": OllamaProvider(env.get("OLLAMA_BASE_URL") or None),
        })

    async def generate(self, prompt: str, response_schema: type[T]) -> ModelResult[T]:
        json_schema = response_schema.model_json_schema()
        attempts: list[Attempt] = []
        rejected_keys: set[str] = set()
        for provider_name, model in self.chain:
            if provider_name in rejected_keys:
                attempts.append(Attempt(provider_name, model, "skipped"))
                continue
            provider = self.providers[provider_name]
            current = prompt
            for call in range(MAX_CALLS_PER_MODEL):
                started = time.monotonic()
                try:
                    raw = await provider.generate(model, current, json_schema)
                    data = validate(raw.text, response_schema, provider_name, model)
                except ProviderError as err:
                    attempts.append(Attempt(provider_name, model, err.kind.value, err.status, _ms(started), call > 0))
                    log.warning("model call failed: %s", err)
                    if err.kind in OUTPUT_ERRORS and call + 1 < MAX_CALLS_PER_MODEL:
                        current = corrective_prompt(prompt, err.detail)
                        continue
                    if err.kind is ErrorKind.AUTH:
                        rejected_keys.add(provider_name)
                    break
                attempts.append(Attempt(provider_name, model, "ok", 200, _ms(started), call > 0))
                log.info("model call ok: %s:%s (%s)", provider_name, raw.model_version, _ms(started))
                return ModelResult(data, provider_name, raw.model_version, model, tuple(attempts),
                                   raw.input_tokens, raw.output_tokens)
        raise AllModelsUnavailable(attempts)


def _ms(started: float) -> int:
    return int((time.monotonic() - started) * 1000)
