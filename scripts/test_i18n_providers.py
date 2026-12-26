import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from i18n_providers import (  # noqa: E402
    BudgetExceededError,
    MockLocalizationProvider,
    OllamaLocalizationProvider,
    OpenAiCompatibleLocalizationProvider,
    TranslationItem,
    create_provider,
)


class LocalizationProviderTests(unittest.TestCase):
    def test_factory_creates_ollama_and_mock_providers(self):
        ollama = create_provider("ollama")
        self.assertIsInstance(ollama, OllamaLocalizationProvider)
        self.assertEqual(ollama.name, "ollama")

        mock = create_provider("mock")
        self.assertIsInstance(mock, MockLocalizationProvider)
        items = [TranslationItem("k1", "Hello", "btn", 20, "legal")]
        translated = mock.translate_batch(items, "es-AR", {}, "")
        self.assertEqual(translated["k1"], "[es-AR] Hello")
        verdicts = mock.judge_batch([(items[0], translated["k1"])], "es-AR", {}, "")
        self.assertTrue(verdicts["k1"].approved)

    def test_budget_cap_blocks_calls_at_limit(self):
        provider = OpenAiCompatibleLocalizationProvider(
            base_url="http://localhost:9999/v1",
            model="test",
            max_budget_usd=5.0,
        )
        provider.estimated_spend_usd = 5.0
        with self.assertRaises(BudgetExceededError):
            provider.translate_batch([TranslationItem("k1", "Hi", "", 10, "standard")], "es", {}, "")


if __name__ == "__main__":
    unittest.main()
