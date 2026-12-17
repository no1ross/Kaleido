"""Mutation self-tests for the configuration reference drift gate."""

import importlib.util
import unittest
from pathlib import Path


spec = importlib.util.spec_from_file_location("check_configuration", Path(__file__).with_name("check-configuration.py"))
checker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checker)


class ConfigurationTests(unittest.TestCase):
    def setUp(self):
        self.sources = {
            "src/Test/Options.cs": '''
public sealed record RootOptions : IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido:Client";
    public NestedOptions Nested { get; init; } = new();
    public IReadOnlyList<TargetOptions> Targets { get; init; } = [];
}
public record SharedSettings
{
    public int Timeout { get; init; }
}
public sealed record NestedOptions : SharedSettings
{
    public bool Enabled { get; init; }
}
public sealed record TargetOptions
{
    public string BaseUrl { get; init; }
}
public sealed record UnrelatedDto
{
    public string ShouldNotAppear { get; init; }
}
''',
            "src/Test/Readers.cs": 'var policy = builder.Configuration["Kaleido:Registry:LocalReaderPolicy"];',
        }
        self.document = '''| Key | Description |
| --- | --- |
| `Kaleido:Client:Nested:Timeout` | safe |
| `Kaleido:Client:Nested:Enabled` | safe |
| `Kaleido:Client:Targets:[]:BaseUrl` | safe |
| `Kaleido:Registry:LocalReaderPolicy` | safe |
'''

    def problems(self):
        return [problem[2] for problem in checker.check(self.sources, self.document)]

    def test_complete_reference_ignores_unrelated_dto(self):
        self.assertEqual([], self.problems())

    def test_new_nested_or_inherited_option_must_be_documented(self):
        self.sources["src/Test/Options.cs"] = self.sources["src/Test/Options.cs"].replace(
            "public bool Enabled", "public string NewSetting { get; init; }\n    public bool Enabled")
        self.assertTrue(any("Kaleido:Client:Nested:NewSetting" in message for message in self.problems()))

    def test_new_direct_reader_must_be_documented(self):
        self.sources["src/Test/Readers.cs"] += '\nvar value = builder.Configuration["Kaleido:NewReader"];'
        self.assertTrue(any("Kaleido:NewReader" in message for message in self.problems()))

    def test_unresolved_direct_reader_fails_closed(self):
        self.sources["src/Test/Readers.cs"] += "\nvar value = builder.Configuration[dynamicKey];"
        self.assertTrue(any("Unresolved direct" in message for message in self.problems()))

    def test_unknown_and_duplicate_reference_claims_fail(self):
        self.document += '| `Kaleido:Client:Nested:enabled` | duplicate |\n| `Kaleido:Bad` | unknown |\n'
        self.assertTrue(any("Duplicate canonical reference" in message for message in self.problems()))
        self.assertTrue(any("Unknown configuration reference" in message for message in self.problems()))

    def test_duplicate_owner_claims_fail(self):
        self.sources["src/Test/Options.cs"] += '''
public sealed record OtherOptions : IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido:Client:Nested";
    public bool Enabled { get; init; }
}
'''
        self.assertTrue(any("Duplicate canonical key" in message for message in self.problems()))

    def test_dictionary_entry_and_array_item_are_distinct_leaves(self):
        self.sources["src/Test/Options.cs"] = self.sources["src/Test/Options.cs"].replace(
            "public NestedOptions Nested", "public IReadOnlyDictionary<string, IReadOnlyList<string>> Registrants { get; init; }\n    public NestedOptions Nested")
        self.document += '| `Kaleido:Client:Registrants:{name}:[]` | safe |\n'
        self.assertEqual([], self.problems())
        self.document = self.document.replace("Registrants:{name}:[]", "Registrants:{name}:Wrong")
        self.assertTrue(any("Unknown configuration reference" in problem for problem in self.problems()))

    def test_wrong_sample_leaf_fails_even_when_parent_is_known(self):
        sample = '{"Kaleido": {"Client": {"Nested": {"Wrong": true}}}}'
        problems = checker.check(self.sources, self.document, {"example.json": sample})
        self.assertTrue(any("Unknown configuration sample key Kaleido:Client:Nested:Wrong" in p[2]
                            for p in problems))

    def test_malformed_sample_and_strict_profile_fail(self):
        samples = {"example.jsonc": '{\n // comment\n "Kaleido": {',
                   "profile.json": '{"Kaleido": { // not valid strict JSON\n }}'}
        problems = checker.check(self.sources, self.document, samples)
        self.assertEqual(set(samples), {p[0] for p in problems if "Malformed configuration sample" in p[2]})

    def test_strict_json_rejects_comments_and_duplicate_keys(self):
        samples = {"comment.json": '{\n // only JSONC allows comments\n "Kaleido": {}}',
                   "duplicate.json": '{"Kaleido": {}, "Kaleido": {}}'}
        problems = checker.check(self.sources, self.document, samples)
        self.assertEqual(set(samples), {p[0] for p in problems if "Malformed configuration sample" in p[2]})

    def test_jsonc_preserves_urls_and_line_start_comments(self):
        sample = '''// standalone comment
{
  "Kaleido": {"Client": {"Targets": [
    {"BaseUrl": "https://customers.example.invalid"}
  ]}}
}
// trailing comment
'''
        parsed = checker.parse_sample(sample, jsonc=True)
        self.assertEqual("https://customers.example.invalid",
                         parsed["Kaleido"]["Client"]["Targets"][0]["BaseUrl"])
        self.assertEqual([], checker.check(self.sources, self.document, {"example.jsonc": sample}))

    def test_sample_key_must_also_have_reference_row(self):
        document = self.document.replace('| `Kaleido:Client:Nested:Enabled` | safe |\n', '')
        sample = '{"Kaleido": {"Client": {"Nested": {"Enabled": true}}}}'
        problems = checker.check(self.sources, document, {"profile.json": sample})
        self.assertTrue(any("sample key Kaleido:Client:Nested:Enabled has no reference row" in p[2]
                            for p in problems))

    def test_dictionary_wildcard_and_empty_array(self):
        self.sources["src/Test/Options.cs"] = self.sources["src/Test/Options.cs"].replace(
            "public NestedOptions Nested", "public IReadOnlyDictionary<string, IReadOnlyList<string>> Registrants { get; init; }\n    public NestedOptions Nested")
        self.document += '| `Kaleido:Client:Registrants:{name}:[]` | safe |\n'
        sample = '{"Kaleido": {"Client": {"Registrants": {"orders": ["id"], "other": []}}}}'
        self.assertEqual([], checker.check(self.sources, self.document, {"profile.json": sample}))
        sample = sample.replace('"other": []', '"other": {"Wrong": true}')
        self.assertTrue(any("Unknown configuration sample key" in p[2] for p in
                            checker.check(self.sources, self.document, {"profile.json": sample})))

    def test_generic_record_does_not_shadow_a_configured_record(self):
        self.sources["src/Test/Options.cs"] += '''
public record RootOptions<T>
{
    public T Value { get; init; }
}
'''
        self.assertEqual([], self.problems())

    def test_unsupported_dictionary_key_fails_closed(self):
        self.sources["src/Test/Options.cs"] = self.sources["src/Test/Options.cs"].replace(
            "public NestedOptions Nested", "public IReadOnlyDictionary<int, string> Counters { get; init; }\n    public NestedOptions Nested")
        self.assertTrue(any("Unsupported configuration dictionary" in message for message in self.problems()))

    def test_code_only_and_positional_records(self):
        self.sources = {"src/Test/Options.cs": '''
public sealed record KaleidoServiceOptions : IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido";
    public IReadOnlyList<Assembly> Assemblies { get; init; }
    public Func<Type, bool> TypeFilter { get; init; }
    public AuthorizationMetadata DefaultAuthorization { get; init; }
}
public sealed record AuthorizationMetadata(string? Policy, IReadOnlyList<string> Roles)
{
    public bool AllowAnonymous { get; init; }
}
'''}
        keys, findings = checker.inventory(self.sources)
        self.assertEqual([], findings)
        self.assertEqual({"kaleido:defaultauthorization:policy", "kaleido:defaultauthorization:roles:[]",
                          "kaleido:defaultauthorization:allowanonymous"}, set(keys))


if __name__ == "__main__":
    unittest.main()
