"""Audit tracked and unignored production resources and declarative UI text. Requires Python 3 and Git."""
import argparse
from collections import Counter, defaultdict
from html.parser import HTMLParser
import json
from pathlib import Path
import re
import subprocess
import sys
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
TEAMS_PACKAGE = "src/VirtualCompany.Infrastructure.Sales/Teams/Package/"
DISPLAY_ATTRIBUTES = {
    "aria-label", "aria-description", "aria-valuetext", "aria-placeholder", "alt", "placeholder",
    "title", "subtitle", "heading", "kicker", "description", "label", "message", "text",
    "emptytext", "emptymessage", "loadingtext", "helptext", "actionlabel", "buttontext",
    "accessibilitylabel", "semanticproperties.description", "semanticproperties.hint",
    "automationproperties.name", "automationproperties.helptext", "prompt", "headertext",
}
PARAMETER = re.compile(r"(?<!\{)\{(\d+)(?:,-?\d+)?(?::[^{}]+)?\}(?!\})")
LOCAL = "~LOC~"
DYNAMIC = "~EXPR~"


def git(*args, data=None):
    return subprocess.run(["git", *args], cwd=ROOT, input=data, capture_output=True, check=True).stdout


def selected(path):
    if any(part in {"obj", "bin", ".codex-build"} for part in path.split("/")):
        return False
    return (path.endswith(".resx") or path.startswith("src/VirtualCompany.Web/") and path.endswith(".razor")
            or path.startswith("src/VirtualCompany.Mobile/") and path.endswith(".xaml")
            or path.startswith(TEAMS_PACKAGE) and path.endswith(".json"))


def snapshot(revision):
    if revision is None:
        names = git("ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", "src")
    else:
        names = git("ls-tree", "-rz", "--name-only", revision, "--", "src")
    paths = sorted(p for p in set(names.decode().split("\0")) if selected(p))
    if revision is None:
        return {p: (ROOT / p).read_bytes() for p in paths if (ROOT / p).is_file()}

    # Read historical blobs in one Git operation, including files absent from the checkout.
    request = "".join(f"{revision}:{p}\n" for p in paths).encode()
    blobs = git("cat-file", "--batch", data=request)
    result = {}
    offset = 0
    for path in paths:
        end = blobs.index(b"\n", offset)
        size = int(blobs[offset:end].split()[-1])
        result[path] = blobs[end + 1:end + 1 + size]
        offset = end + 2 + size
    return result


def entries(data):
    result = {}
    duplicates = []
    for node in ET.fromstring(data).findall("data"):
        key = node.attrib["name"]
        if key in result:
            duplicates.append(key)
        result[key] = node.findtext("value") or ""
    return result, duplicates


def catalog(files):
    counts = Counter()
    problems = []
    identical = []
    for path, data in files.items():
        if not path.endswith(".resx") or re.search(r"\.[a-z]{2}(?:-[A-Z]{2})?\.resx$", path):
            continue
        swedish = path[:-5] + ".sv-SE.resx"
        source, duplicates = entries(data)
        parent = path[:-5] + ".sv.resx"
        exact, exact_duplicates = entries(files[swedish]) if swedish in files else ({}, [])
        neutral, neutral_duplicates = entries(files[parent]) if parent in files else ({}, [])
        target = {**neutral, **exact}
        counts.update(families=1, paired=int(swedish in files or parent in files),
                      exact_pairs=int(swedish in files), source=len(source))
        counts["direct"] += sum(bool(exact.get(key, "").strip()) for key in source)
        problems.extend((parent, "duplicate key", key) for key in neutral_duplicates)
        problems.extend((path, "duplicate key", key) for key in duplicates)
        problems.extend((swedish, "duplicate key", key) for key in exact_duplicates)
        if swedish not in files and parent not in files:
            problems.append((path, "missing Swedish catalog", ""))
        for key in sorted(target.keys() - source.keys()):
            problems.append((swedish, "Swedish-only key", key))
        for key, value in source.items():
            translation = target.get(key)
            if translation is None or not translation.strip():
                problems.append((path, "missing or blank Swedish", key))
                continue
            counts["available"] += 1
            if value == translation:
                identical.append((path, key, value))
            if sorted(PARAMETER.findall(value)) != sorted(PARAMETER.findall(translation)):
                problems.append((path, "numbered placeholder mismatch", key))
    for path in files:
        if path.endswith(".sv-SE.resx") and path.replace(".sv-SE.resx", ".resx") not in files:
            problems.append((path, "missing source catalog", ""))
    counts["identical"] = len(identical)
    return counts, problems, identical


def balanced(source, start):
    opening = source[start]
    closing = {"(": ")", "[": "]"}[opening]
    depth = 1
    quote = None
    i = start + 1
    while i < len(source):
        c = source[i]
        if quote:
            if c == "\\":
                i += 1
            elif c == quote:
                quote = None
        elif c in "\"'":
            quote = c
        elif c == opening:
            depth += 1
        elif c == closing:
            depth -= 1
            if not depth:
                return i + 1
        i += 1
    return start


NAME = re.compile(r"\w+")
MEMBER = re.compile(r"\??\.\w+")


def mask_razor(source, localizers):
    source = re.split(r"(?m)^\s*@(?:code|functions)\s*\{", source, maxsplit=1)[0]
    source = re.sub(r"@\*.*?\*@", lambda match: "\n" * match[0].count("\n"), source, flags=re.S)
    source = re.sub(r"(?m)^[ \t]*@(?:using|inject|inherits|page|implements|attribute|namespace|layout|rendermode|typeparam)\b[^\n]*", "", source)
    chunks = []
    i = 0
    while (at := source.find("@", i)) >= 0:
        chunks.append(source[i:at])
        i = at + 1
        name = NAME.match(source, i)
        if name:
            i = name.end()
        elif i >= len(source) or source[i] != "(":
            chunks.append("@")
            continue
        while i < len(source):
            if source[i] in "([":
                end = balanced(source, i)
                if i == end:
                    break
                i = end
            elif member := MEMBER.match(source, i):
                i = member.end()
            else:
                break
        expression = source[at + 1:i]
        lookup = re.match(r"\(?\s*(\w+)\[", expression)
        marker = LOCAL if lookup and lookup[1] in localizers else DYNAMIC
        # Preserve words around values in straightforward interpolated captions and attributes.
        if expression.startswith('($"') and expression.endswith('")'):
            template = expression[3:-2]
            simple = re.sub(r"\{[^{}]*\}", DYNAMIC, template)
            if "{" not in simple and "}" not in simple and '"' not in simple:
                marker = simple
        chunks.append(marker + "\n" * expression.count("\n"))
    chunks.append(source[i:])
    return "".join(chunks)


class Markup(HTMLParser):
    def __init__(self, path):
        super().__init__(convert_charrefs=True)
        self.path = path
        self.sites = []
        self.suppressed = False

    def classify(self, value, kind):
        if not value:
            return
        value = " ".join(value.split())
        if self.path.endswith(".xaml") and value.startswith("{"):
            if re.fullmatch(r"\{\w+:MobileText\s+[^}]+\}", value):
                value = LOCAL
            elif value.startswith("{Binding"):
                formatted = re.search(r"""StringFormat\s*=\s*['"]([^'"]+)['"]""", value)
                value = DYNAMIC if not formatted else PARAMETER.sub(DYNAMIC, formatted[1].removeprefix("{}"))
        plain = value.replace(LOCAL, "").replace(DYNAMIC, "").strip()
        if re.search(r'[{};=<>"]|=>', plain):
            return
        if re.search(r"[^\W\d_]", plain):
            category = "mixed" if LOCAL in value or DYNAMIC in value else "fixed"
        elif LOCAL in value:
            category = "localized"
        elif DYNAMIC in value:
            category = "dynamic"
        else:
            return
        self.sites.append((self.path, self.getpos()[0], kind, category, value))

    def handle_starttag(self, tag, attrs):
        self.suppressed = tag in {"script", "style"} or self.path.endswith(".xaml") and tag == "color"
        if not self.suppressed:
            for name, value in attrs:
                if name in DISPLAY_ATTRIBUTES:
                    self.classify(value, name)

    def handle_endtag(self, tag):
        if tag in {"script", "style", "color"}:
            self.suppressed = False

    def handle_data(self, data):
        if not self.suppressed:
            self.classify(data, "body")


def surface(path):
    if path.endswith(".xaml"):
        return "Mobile XAML"
    pieces = path.split("/")
    return "Web Teams" if "Teams" in pieces or "Teams" in pieces[-1] else "Web Razor"


def inspect(files):
    counts, problems, identical = catalog(files)
    sources = {p: data.decode("utf-8-sig") for p, data in files.items() if p.endswith((".razor", ".xaml"))}
    localizers = set()
    for source in sources.values():
        localizers.update(re.findall(r"@inject\s+(?:[\w.]+\.)?IStringLocalizer<[^>]+>\s+(\w+)", source))
    surfaces = defaultdict(Counter)
    sites = []
    for path, source in sources.items():
        parser = Markup(path)
        if path.endswith(".razor"):
            source = mask_razor(source, localizers)
        parser.feed(source)
        parser.close()
        sites.extend(parser.sites)
        result = surfaces[surface(path)]
        result["files"] += 1
        result.update(s[3] for s in parser.sites)

    manifest = json.loads(files.get(TEAMS_PACKAGE + "manifest.template.json", b"{}"))
    localization = manifest.get("localizationInfo", {})
    dictionary = next((lang["file"] for lang in localization.get("additionalLanguages", [])
                       if lang.get("languageTag", "").lower() in {"sv", "sv-se"}), None)
    teams = json.loads(files.get(TEAMS_PACKAGE + str(dictionary), b"{}"))
    fields = [f"{parent}.{name}" for parent in ("name", "description") for name in manifest.get(parent, {})]
    teams_coverage = (sum(bool(teams.get(field, "").strip()) for field in fields), len(fields))
    return counts, problems, identical, surfaces, sites, teams_coverage


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", help="Compare the working tree with this Git revision (for example HEAD)")
    parser.add_argument("--details", action="store_true", help="List current fixed and mixed candidates with source locations")
    parser.add_argument("--identical", action="store_true", help="List identical English/Swedish resource entries for language review")
    args = parser.parse_args()
    for revision in ([args.baseline, None] if args.baseline else [None]):
        counts, problems, identical, surfaces, sites, teams = inspect(snapshot(revision))
        print("\n" + (git("rev-parse", "--short", revision).decode().strip() if revision else "Working tree"))
        print(f"Resource families paired {counts['paired']}/{counts['families']} ({counts['exact_pairs']} exact sv-SE) | "
              f"direct nonblank sv-SE keys {counts['direct']} | "
              f"nonblank Swedish keys {counts['available']}/{counts['source']} | "
              f"identical values {counts['identical']} | resource findings {len(problems)}")
        for path, why, key in problems:
            print(f"  {path}: {why}: {key}")
        for label, totals in sorted(surfaces.items()):
            print(f"{label}: {totals['files']} files | {totals['localized']} localized | "
                  f"{totals['fixed']} fixed | {totals['mixed']} mixed | {totals['dynamic']} dynamic")
        print(f"Teams package localized name/description fields: {teams[0]}/{teams[1]}")
        if args.details and not revision:
            for path, line, kind, category, value in sites:
                if category in {"fixed", "mixed"}:
                    print(f"{path}:{line} {kind} {category}: {value}")
        if args.identical and not revision:
            for path, key, value in identical:
                print(f"{path} {key}: {value}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
