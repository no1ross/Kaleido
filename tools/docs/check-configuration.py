"""Check configuration reference rows and JSON examples against source-derived leaves.

Run from the repository root: python3 tools/docs/check-configuration.py
The bounded source parser follows IKaleidoOptions records, the two explicit BindOver
owners, nested records, collections, and literal/indexed direct configuration reads.
It does not infer arbitrary computed paths, reflection-based binders, or runtime JSON values.
"""

import json
import re
import subprocess
import sys
from pathlib import Path

DOC = "docs/CONFIGURATION.md"
EXAMPLES = "docs/guide/examples"
SAMPLES = ("kaleido-settings.jsonc", "direct-service.json", "central-participant.json",
           "authority.json", "combined-router.json", "mcp-reader.json", "local-development.json")
TYPE = re.compile(r"\b(?:public|internal) +(?:sealed +)?record +([A-Za-z_]\w*)")
POSITIONAL = re.compile(r"\bpublic\s+(?:sealed\s+)?record\s+(\w+)\s*\(([^)]*)\)")
PATH = re.compile(r'IKaleidoOptions\.ConfigurationPath\s*=>\s*(?:"([^"]+)"|(SectionName))')
SECTION = re.compile(r'\bconst\s+string\s+SectionName\s*=\s*"([^"]+)"')
INDEXER = re.compile(r'\b(?:builder\.)?[Cc]onfiguration\s*\[')
GET_VALUE = re.compile(r'\b(?:builder\.)?[Cc]onfiguration\.GetValue(?:<[^>]+>)?\(\s*"([^"]+)"')
SECTION_VALUE = re.compile(r'\b(?:builder\.)?[Cc]onfiguration\.GetSection\(\s*"([^"]+)"\s*\)\.Value')
ROW = re.compile(r'^\|\s*`([^`|]+)`\s*\|')
CODE_ONLY = {"KaleidoServiceOptions": {"Assemblies", "TypeFilter"},
             "KaleidoHttpServerOptions": {"TrustCorrelationIdentity"}}
EXTRA_OWNERS = {"KaleidoHttpServerOptions", "KaleidoOpenTelemetryOptions"}


def tracked_files():
    output = subprocess.run(["git", "ls-files", "-z"], capture_output=True, check=True).stdout
    return [path for path in output.decode("utf-8").split("\0") if path]


def blocks(text):
    for match in TYPE.finditer(text):
        start = text.find("{", match.end())
        if start < 0:
            continue
        header = text[match.end():start]
        if ";" in header or header.lstrip().startswith("<"):
            continue
        bases = header.rsplit(":", 1)[1].strip() if ":" in header else ""
        depth = 1
        for index in range(start + 1, len(text)):
            if text[index] == "{":
                depth += 1
            elif text[index] == "}":
                depth -= 1
                if not depth:
                    yield match.group(1), bases, text[start + 1:index]
                    break


def properties(body):
    for line in body.splitlines():
        declaration, separator, accessor = line.strip().partition("{")
        words = declaration.split()
        if not separator or len(words) < 3 or words[0] != "public":
            continue
        methods = accessor.partition("}")[0].replace(" ", "")
        if methods.startswith(("get;init;", "get;set;")):
            yield " ".join(words[1:-1]), words[-1]


def inventory(sources):
    records, roots, findings = {}, {}, []
    for path, text in sources.items():
        for name, bases, body in blocks(text):
            if name in records:
                findings.append((path, 1, f"Record {name} is ambiguous; configuration inventory cannot resolve it."))
                continue
            members = list(properties(body))
            positional = POSITIONAL.search(text[:text.find(body)])
            if positional and positional.group(1) == name:
                members += [(part.rsplit(" ", 1)[0].strip(), part.rsplit(" ", 1)[1].strip())
                               for part in positional.group(2).split(",") if " " in part.strip()]
            records[name] = (bases, members, path)
            if "IKaleidoOptions" in bases:
                match = PATH.search(body)
                section = SECTION.search(body)
                if match and (match.group(1) or section):
                    roots[name] = match.group(1) or section.group(1)
                else:
                    findings.append((path, 1, f"Cannot resolve ConfigurationPath of {name}."))
            elif name in EXTRA_OWNERS:
                section = SECTION.search(body)
                if section:
                    roots[name] = section.group(1)
                else:
                    findings.append((path, 1, f"Cannot resolve SectionName of {name}."))
    if "KaleidoOpenTelemetryOptions" in roots and not roots["KaleidoOpenTelemetryOptions"].startswith("Kaleido:"):
        roots["KaleidoOpenTelemetryOptions"] = "Kaleido:" + roots["KaleidoOpenTelemetryOptions"]

    claims = {}

    def walk(kind, prefix, owner, stack):
        kind = kind.rstrip("?").strip()
        name, opening, remainder = kind.partition("<")
        member = remainder[:-1].strip() if opening and kind.endswith(">") else None
        if name in ("IReadOnlyDictionary", "IDictionary", "Dictionary") and member is not None:
            key, separator, value = member.partition(",")
            if not separator or key.strip() != "string":
                findings.append((records[owner][2], 1, f"Unsupported configuration dictionary {kind}."))
                return
            walk(value.strip(), prefix + ":{name}", owner, stack)
        elif name in ("IReadOnlyList", "IReadOnlyCollection", "IEnumerable", "List") and member is not None:
            walk(member, prefix + ":[]", owner, stack)
        elif kind.endswith("[]"):
            walk(kind[:-2], prefix + ":[]", owner, stack)
        elif kind in records:
            if kind in stack:
                findings.append((records[kind][2], 1, f"Recursive configuration record {kind}."))
                return
            bases, props, path = records[kind]
            inherited = [base.strip() for base in bases.split(",") if base.strip() in records]
            for base in inherited:
                walk(base, prefix, owner, stack + (kind,))
            for prop_type, key in props:
                if key not in CODE_ONLY.get(kind, ()):
                    walk(prop_type, prefix + ":" + key, owner, stack + (kind,))
        else:
            claims.setdefault(prefix.casefold(), []).append((prefix, owner))

    nested_roots = {kind.rstrip("?").strip() for parent, prefix in roots.items()
                    for kind, property_name in records[parent][1]
                    if roots.get(kind.rstrip("?").strip()) == prefix + ":" + property_name}
    for name, section in roots.items():
        if name not in nested_roots:
            walk(name, section, name, ())
    for path, text in sources.items():
        for number, line in enumerate(text.splitlines(), 1):
            if path.endswith(("OtlpExportSettings.cs", "KaleidoOptionsConfigurationExtensions.cs")):
                continue
            for match in (*GET_VALUE.finditer(line), *SECTION_VALUE.finditer(line)):
                key = match.group(1)
                claims.setdefault(key.casefold(), [(key, f"direct reader {path}:{number}")])
            for indexed in INDEXER.finditer(line):
                end = line.find("]", indexed.end())
                if end < 0:
                    findings.append((path, number, "Unresolved direct IConfiguration reader; add a source-derived key rule."))
                    continue
                literal = line[indexed.end():end].strip()
                if not (literal.startswith(('"', '$"')) and literal.endswith('"') and literal.count('"') == 2):
                    findings.append((path, number, "Unresolved direct IConfiguration reader; add a source-derived key rule."))
                    continue
                key = re.sub(r"\{[^{}]+\}", "{name}", literal[2:-1]) if literal.startswith('$"') else literal[1:-1]
                if not key or "{" in key and "{name}" not in key:
                    findings.append((path, number, "Unresolved direct IConfiguration key."))
                    continue
                if key.startswith("ConnectionStrings:"):
                    continue
                claims.setdefault(key.casefold(), [(key, f"direct reader {path}:{number}")])
    for entries in claims.values():
        if len(entries) > 1:
            owners = ", ".join(owner for _, owner in entries)
            findings.append((records[entries[0][1]][2] if entries[0][1] in records else DOC, 1,
                             f"Duplicate canonical key {entries[0][0]} claimed by {owners}."))
    return {key: entries[0][0] for key, entries in claims.items()}, findings


def parse_sample(text, jsonc=False):
    """Accept only whole-line comments in the annotated example; keep URLs untouched."""
    if jsonc:
        text = "\n".join("" if line.lstrip().startswith("//") else line
                         for line in text.split("\n"))

    def unique_object(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError(f"Duplicate JSON key {key!r}.")
            result[key] = value
        return result

    def invalid_constant(value):
        raise ValueError(f"Non-JSON value {value}.")

    return json.loads(text, object_pairs_hook=unique_object, parse_constant=invalid_constant)


def sample_leaves(value, prefix=""):
    """Yield concrete leaves (or empty containers) with array indices normalized."""
    if isinstance(value, dict):
        if not value:
            yield prefix, True
        for key, child in value.items():
            yield from sample_leaves(child, f"{prefix}:{key}" if prefix else key)
    elif isinstance(value, list):
        if not value:
            yield prefix + ":[]", True
        for child in value:
            yield from sample_leaves(child, prefix + ":[]")
    else:
        yield prefix, False


def matches_sample(pattern, concrete, container=False):
    parts = pattern.casefold().split(":")
    actual = concrete.casefold().split(":")
    if len(parts) < len(actual) or (len(parts) != len(actual) and not container):
        return False
    return all(expected == segment or expected == "{name}" and bool(segment) and segment != "[]"
               for expected, segment in zip(parts, actual))


def check(sources, document, samples=None):
    keys, findings = inventory(sources)
    rows = {}
    for number, line in enumerate(document.splitlines(), 1):
        match = ROW.match(line)
        if not match:
            continue
        key = match.group(1)
        if not (key.startswith("Kaleido:") or key.startswith("ConnectionStrings:")):
            continue
        canonical = key.casefold()
        if canonical in rows:
            findings.append((DOC, number, f"Duplicate canonical reference row {key} (first on line {rows[canonical]})."))
        rows[canonical] = number
        if canonical not in keys:
            findings.append((DOC, number, f"Unknown configuration reference key {key}."))
    for canonical, key in sorted(keys.items()):
        if canonical not in rows:
            findings.append((DOC, 1, f"Bindable configuration key {key} has no reference row."))
    for path, text in (samples or {}).items():
        try:
            sample = parse_sample(text, jsonc=path.endswith(".jsonc"))
        except ValueError as error:
            findings.append((path, getattr(error, "lineno", 1), f"Malformed configuration sample: {error}"))
            continue
        if not isinstance(sample, dict):
            findings.append((path, 1, "Configuration sample must be a JSON object."))
            continue
        for leaf, container in sample_leaves(sample):
            if not any(matches_sample(key, leaf, container) for key in keys.values()):
                findings.append((path, 1, f"Unknown configuration sample key {leaf}."))
            elif not any(matches_sample(key, leaf, container) for key in rows):
                findings.append((path, 1, f"Configuration sample key {leaf} has no reference row."))
    return findings


def main():
    files = tracked_files()
    sources = {path: Path(path).read_text(encoding="utf-8") for path in files
               if path.startswith("src/") and path.endswith(".cs")}
    if not Path(DOC).exists():
        print(f"::error file={DOC},line=1::Configuration reference is missing.")
        return 1
    samples = {}
    missing = []
    for name in SAMPLES:
        path = f"{EXAMPLES}/{name}"
        if Path(path).exists():
            samples[path] = Path(path).read_text(encoding="utf-8")
        else:
            missing.append((path, 1, "Configuration sample is missing."))
    findings = missing + check(sources, Path(DOC).read_text(encoding="utf-8"), samples)
    for path, number, message in findings:
        print(f"::error file={path},line={number}::{message}")
    print(f"Configuration reference: {len(findings)} problem(s).")
    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main())
