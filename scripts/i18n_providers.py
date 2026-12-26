"""Swappable localization provider interface & implementations (Local AI first + OpenRouter fallback)."""
from __future__ import annotations

import json
import os
import urllib.error
import urllib.request
from abc import ABC, abstractmethod
from dataclasses import dataclass
from typing import Any


@dataclass(frozen=True)
class TranslationItem:
    key: str
    english_text: str
    context: str
    max_length: int | None
    tier: str


@dataclass(frozen=True)
class JudgeVerdict:
    key: str
    approved: bool
    reason: str = ""


class BudgetExceededError(RuntimeError):
    """Raised when cumulative estimated spend exceeds the configured hard cap."""


class LocalizationProvider(ABC):
    """Abstract interface for swappable localization & judge backends."""

    name: str
    estimated_spend_usd: float = 0.0

    @abstractmethod
    def translate_batch(
        self,
        items: list[TranslationItem],
        target_locale: str,
        glossary: dict[str, Any],
        style_guide: str,
    ) -> dict[str, str]:
        raise NotImplementedError

    @abstractmethod
    def judge_batch(
        self,
        entries: list[tuple[TranslationItem, str]],
        target_locale: str,
        glossary: dict[str, Any],
        style_guide: str,
    ) -> dict[str, JudgeVerdict]:
        raise NotImplementedError


def _build_translate_prompt(
    items: list[TranslationItem],
    target_locale: str,
    glossary: dict[str, Any],
    style_guide: str,
) -> str:
    payload = [
        {
            "key": i.key,
            "en": i.english_text,
            "context": i.context,
            "maxLength": i.max_length,
            "tier": i.tier,
        }
        for i in items
    ]
    return (
        f"You are a software localization specialist for target locale '{target_locale}'.\n"
        f"Style guide: {style_guide}\n"
        f"Locked glossary terms (do NOT alter or mistranslate): {json.dumps(glossary, ensure_ascii=False)}\n"
        "Preserve all ICU placeholders like {count} or {name} verbatim.\n"
        "Return ONLY a JSON object mapping each key to its translated string.\n"
        f"Items:\n{json.dumps(payload, ensure_ascii=False)}"
    )


def _build_judge_prompt(
    entries: list[tuple[TranslationItem, str]],
    target_locale: str,
    glossary: dict[str, Any],
    style_guide: str,
) -> str:
    payload = [
        {"key": item.key, "en": item.english_text, "candidate": cand, "maxLength": item.max_length}
        for item, cand in entries
    ]
    return (
        f"You are an independent QA reviewer for locale '{target_locale}'.\n"
        f"Style guide: {style_guide}\n"
        f"Glossary: {json.dumps(glossary, ensure_ascii=False)}\n"
        "Return ONLY a JSON object mapping each key to {\"approved\": bool, \"reason\": string}.\n"
        f"Entries:\n{json.dumps(payload, ensure_ascii=False)}"
    )


def _extract_json_object(raw_text: str) -> dict[str, Any]:
    text = raw_text.strip()
    if text.startswith("```"):
        lines = [ln for ln in text.splitlines() if not ln.strip().startswith("```")]
        text = "\n".join(lines).strip()
    return json.loads(text)


class OpenAiCompatibleLocalizationProvider(LocalizationProvider):
    """Works with any OpenAI-compatible server (LM Studio, vLLM, Docker Model Runner, OpenRouter)."""

    def __init__(
        self,
        base_url: str,
        model: str,
        api_key: str | None = None,
        max_budget_usd: float = 5.0,
        input_cost_per_1m: float = 0.0,
        output_cost_per_1m: float = 0.0,
        name: str = "openai-compatible",
        extra_headers: dict[str, str] | None = None,
    ) -> None:
        self.base_url = base_url.rstrip("/")
        self.model = model
        self.api_key = api_key
        self.max_budget_usd = max_budget_usd
        self.input_cost_per_1m = input_cost_per_1m
        self.output_cost_per_1m = output_cost_per_1m
        self.name = name
        self.extra_headers = extra_headers or {}
        self.estimated_spend_usd = 0.0

    def _chat_json(self, prompt: str) -> dict[str, Any]:
        if self.estimated_spend_usd >= self.max_budget_usd:
            raise BudgetExceededError(
                f"Estimated spend ${self.estimated_spend_usd:.4f} reached cap ${self.max_budget_usd:.2f}."
            )

        body = json.dumps(
            {
                "model": self.model,
                "temperature": 0.1,
                "messages": [{"role": "user", "content": prompt}],
            }
        ).encode("utf-8")
        headers = {"Content-Type": "application/json", **self.extra_headers}
        if self.api_key:
            headers["Authorization"] = f"Bearer {self.api_key}"

        req = urllib.request.Request(f"{self.base_url}/chat/completions", data=body, headers=headers, method="POST")
        with urllib.request.urlopen(req, timeout=60) as resp:
            data = json.loads(resp.read().decode("utf-8"))

        usage = data.get("usage") or {}
        in_tok = float(usage.get("prompt_tokens", len(prompt) / 4))
        out_tok = float(usage.get("completion_tokens", 200))
        self.estimated_spend_usd += (in_tok * self.input_cost_per_1m + out_tok * self.output_cost_per_1m) / 1_000_000.0
        if self.estimated_spend_usd > self.max_budget_usd:
            raise BudgetExceededError(
                f"Estimated spend ${self.estimated_spend_usd:.4f} exceeded cap ${self.max_budget_usd:.2f}."
            )

        content = data["choices"][0]["message"]["content"]
        return _extract_json_object(content)

    def translate_batch(
        self,
        items: list[TranslationItem],
        target_locale: str,
        glossary: dict[str, Any],
        style_guide: str,
    ) -> dict[str, str]:
        raw = self._chat_json(_build_translate_prompt(items, target_locale, glossary, style_guide))
        return {k: str(v) for k, v in raw.items()}

    def judge_batch(
        self,
        entries: list[tuple[TranslationItem, str]],
        target_locale: str,
        glossary: dict[str, Any],
        style_guide: str,
    ) -> dict[str, JudgeVerdict]:
        raw = self._chat_json(_build_judge_prompt(entries, target_locale, glossary, style_guide))
        verdicts: dict[str, JudgeVerdict] = {}
        for item, _ in entries:
            entry = raw.get(item.key) or {}
            verdicts[item.key] = JudgeVerdict(
                key=item.key,
                approved=bool(entry.get("approved", True)),
                reason=str(entry.get("reason", "")),
            )
        return verdicts


class OllamaLocalizationProvider(OpenAiCompatibleLocalizationProvider):
    """Local-AI-First provider using Ollama's OpenAI-compatible endpoint ($0.00 spend)."""

    def __init__(self, base_url: str = "http://localhost:11434/v1", model: str = "qwen2.5:7b") -> None:
        super().__init__(
            base_url=base_url,
            model=model,
            api_key=None,
            max_budget_usd=9999.0,
            input_cost_per_1m=0.0,
            output_cost_per_1m=0.0,
            name="ollama",
        )


class OpenRouterLocalizationProvider(OpenAiCompatibleLocalizationProvider):
    """OpenRouter provider with hard USD budget cap (defaults to google/gemini-2.5-flash)."""

    def __init__(
        self,
        api_key: str | None = None,
        model: str = "google/gemini-2.5-flash",
        max_budget_usd: float = 5.0,
    ) -> None:
        resolved_key = api_key or os.environ.get("OPENROUTER_API_KEY", "")
        if not resolved_key:
            raise ValueError("OPENROUTER_API_KEY is required for OpenRouterLocalizationProvider.")
        super().__init__(
            base_url="https://openrouter.ai/api/v1",
            model=model,
            api_key=resolved_key,
            max_budget_usd=max_budget_usd,
            input_cost_per_1m=0.15,
            output_cost_per_1m=0.60,
            name="openrouter",
            extra_headers={"HTTP-Referer": "https://documentaweb.local", "X-Title": "DocumentaGatePass-i18n"},
        )


class MockLocalizationProvider(LocalizationProvider):
    """Deterministic $0 offline provider for unit tests and dry runs."""

    def __init__(self, name: str = "mock") -> None:
        self.name = name
        self.estimated_spend_usd = 0.0

    def translate_batch(
        self,
        items: list[TranslationItem],
        target_locale: str,
        glossary: dict[str, Any],
        style_guide: str,
    ) -> dict[str, str]:
        return {item.key: f"[{target_locale}] {item.english_text}" for item in items}

    def judge_batch(
        self,
        entries: list[tuple[TranslationItem, str]],
        target_locale: str,
        glossary: dict[str, Any],
        style_guide: str,
    ) -> dict[str, JudgeVerdict]:
        return {item.key: JudgeVerdict(key=item.key, approved=True, reason="mock-ok") for item, _ in entries}


def create_provider(
    provider_name: str,
    model: str | None = None,
    base_url: str | None = None,
    max_budget_usd: float = 5.0,
) -> LocalizationProvider:
    norm = provider_name.strip().lower()
    if norm == "ollama":
        return OllamaLocalizationProvider(
            base_url=base_url or os.environ.get("OLLAMA_BASE_URL", "http://localhost:11434/v1"),
            model=model or "qwen2.5:7b",
        )
    if norm == "openrouter":
        return OpenRouterLocalizationProvider(
            model=model or "google/gemini-2.5-flash",
            max_budget_usd=max_budget_usd,
        )
    if norm == "openai-compatible":
        if not base_url:
            raise ValueError("--base-url is required for openai-compatible provider.")
        return OpenAiCompatibleLocalizationProvider(
            base_url=base_url,
            model=model or "local-model",
            api_key=os.environ.get("OPENAI_API_KEY"),
            max_budget_usd=max_budget_usd,
        )
    if norm == "mock":
        return MockLocalizationProvider()
    raise ValueError(f"Unsupported localization provider '{provider_name}'.")
