# Makes the CSV files of the model of this code base: its folders, files, C# types and docs, and how they refer to one another.
# It reads the files git tracks, so run it from anywhere inside the repo:  python generate.py
# The output goes beside this script and is the same for the same commit. References are found by name, not by compiling, so a
# type is only linked when its name is unique in the code base and at least 4 letters long. The model is a map, not a proof.
# "lines" on a file, folder or type is lines of code: blank lines and lines holding only a comment are not counted. A doc's
# "lines" is its whole length. Comments are found by scanning the text, not compiling it, so the counts are close, not exact.
import csv, os, re, subprocess, sys

here = os.path.dirname(os.path.abspath(__file__))
root = subprocess.check_output(["git", "rev-parse", "--show-toplevel"], cwd=here, text=True).strip()
tracked = subprocess.check_output(["git", "ls-files"], cwd=root, text=True).splitlines()

LANGS = {".cs": "csharp", ".razor": "razor", ".js": "javascript", ".css": "css", ".md": "markdown", ".ps1": "powershell",
         ".py": "python", ".json": "json", ".csproj": "project", ".yml": "yaml"}
SKIP = ("wwwroot/lib/", "/Fixtures/", "backups/", "data/")


def keep(p):
    ext = os.path.splitext(p)[1]
    return ext in LANGS and not any(s in p for s in SKIP) and not p.endswith(".Designer.cs") and not p.startswith("models/") \
        and not p.endswith(("package-lock.json", ".min.js"))


def layer(p):
    if p.startswith("tests/"): return "tests"
    if p.startswith(("docs/", "README.md", "CLAUDE.md")): return "docs"
    if p.startswith("src/Linkbase/Core/"): return "core"
    if p.startswith("src/Linkbase/Domains/"): return "domain"
    if p.startswith("src/Linkbase/Data/"): return "data"
    if p.startswith(("src/Linkbase/Components/", "src/Linkbase/wwwroot/")): return "ui"
    if p.startswith(("scripts/", "deploy/")) or "/" not in p: return "tooling"
    return "app"


# Strings are matched along with comments, so that a "//" inside a string is not taken for a comment.
JS_STRING = r'''(?P<string>"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|`(?:\\.|[^`\\])*`)'''
PLAIN_STRING = r'''(?P<string>"(?:\\.|[^"\\\n])*"|'[^'\n]*')'''
SLASHES = r"(?P<comment>//[^\n]*|/\*[\s\S]*?\*/)"
HASH = r"(?P<comment>(?<!\S)#[^\n]*)"
XML = r"(?P<comment><!--[\s\S]*?-->)"
SYNTAX = {
    "javascript": JS_STRING + "|" + SLASHES,
    "css": PLAIN_STRING + r"|(?P<comment>/\*[\s\S]*?\*/)",
    "json": r'''(?P<string>"(?:\\.|[^"\\\n])*")|''' + SLASHES,
    # Razor mixes markup, where an apostrophe is just text, with C#, so only comments that are plainly comments count.
    "razor": r"(?P<comment>@\*[\s\S]*?\*@|<!--[\s\S]*?-->|^[ \t]*//[^\n]*|^[ \t]*/\*[\s\S]*?\*/)",
    "powershell": PLAIN_STRING + r"|(?P<comment><#[\s\S]*?#>|(?<!\S)#[^\n]*)",
    "python": PLAIN_STRING + "|" + HASH,
    "yaml": PLAIN_STRING + "|" + HASH,
    "project": XML,
    "markdown": XML,
}


def blank(s): return re.sub(r"[^\n]", " ", s)


# C# strings nest (an interpolation hole can hold another string), which a pattern cannot follow, so C# is scanned instead.
CS_TOKEN = re.compile(r"""(?P<comment>//[^\n]*|/\*[\s\S]*?\*/)|(?P<char>'(?:\\.|[^'\\\n])+')|(?P<quote>[$@]*"+)|(?P<brace>[{}])""")


def string_end(src, m):
    """Where the string opened by the match m ends."""
    prefix, quotes = m.group().rstrip('"'), len(m.group()) - len(m.group().rstrip('"'))
    i = m.end()
    if "@" in prefix:
        i = m.start() + len(prefix) + 1  # any further quotes are doubled ones inside a verbatim string, or its end
    elif quotes >= 3:  # raw: ends at the same number of quotes
        end = src.find('"' * quotes, i)
        return len(src) if end < 0 else end + quotes
    elif quotes == 2:
        return i  # empty
    while i < len(src):
        if "@" in prefix and src.startswith('""', i): i += 2
        elif "@" not in prefix and src[i] == "\\": i += 2
        elif src[i] == '"': return i + 1
        elif "$" in prefix and src.startswith("{{", i): i += 2
        elif "$" in prefix and src[i] == "{": i = hole_end(src, i + 1)
        else: i += 1
    return len(src)


def hole_end(src, i):
    """Where the interpolation hole whose inside starts at i ends."""
    depth = 1
    while depth and (m := CS_TOKEN.search(src, i)):
        i = string_end(src, m) if m.lastgroup == "quote" else m.end()
        if m.lastgroup == "brace": depth += 1 if m.group() == "{" else -1
    return i if not depth else len(src)


def strip_csharp(src, strings):
    out, done, i = [], 0, 0
    while m := CS_TOKEN.search(src, i):
        i = string_end(src, m) if m.lastgroup == "quote" else m.end()
        if m.lastgroup == "comment" or (strings and m.lastgroup in ("quote", "char")):
            out += [src[done:m.start()], blank(src[m.start():i])]
            done = i
    return "".join(out) + src[done:]


def strip(src, language, strings=False):
    """src with its comments (and, if asked, its strings) turned to spaces, so every position and line stays where it was."""
    if language == "csharp": return strip_csharp(src, strings)

    def sub(m):
        drop = m.lastgroup == "comment" or strings
        return blank(m.group()) if drop else m.group()
    return re.sub(SYNTAX[language], sub, src, flags=re.M)


def count(code): return sum(1 for line in code.split("\n") if line.strip())


def language(p): return LANGS[os.path.splitext(p)[1]]


def end_of(bare, pos):
    """Where the declaration starting at pos ends: its closing brace, or the semicolon of one with no body."""
    braces = parens = 0
    for i in range(pos, len(bare)):
        c = bare[i]
        if c == "{": braces += 1
        elif c == "}":
            braces -= 1
            if braces == 0 and parens == 0: return i + 1
        elif c in "([": parens += 1
        elif c in ")]": parens -= 1
        elif c == ";" and braces == 0 and parens == 0: return i + 1
    return len(bare)


files = [p for p in tracked if keep(p)]
text = {p: open(os.path.join(root, p), encoding="utf-8-sig", errors="replace").read() for p in files}

DECL = re.compile(r"^[ \t]*(?:(?:public|internal|private|protected|sealed|abstract|static|partial|readonly|file|unsafe)\s+)*"
                  r"(record\s+struct|record\s+class|record|class|struct|interface|enum)\s+(\w+)", re.M)
NS = re.compile(r"^\s*namespace\s+([\w.]+)", re.M)


def base_list(src, pos):
    """The names after the colon of a declaration starting at pos, ignoring a primary constructor and generics."""
    end = len(src)
    depth = 0
    out = []
    i = pos
    while i < end:
        c = src[i]
        if c in "(<": depth += 1
        elif c in ")>": depth -= 1
        elif depth == 0 and c in "{;=": break
        elif depth == 0: out.append(c)
        i += 1
    head = re.sub(r"\bwhere\b.*", "", "".join(out), flags=re.S)
    if ":" not in head: return []
    return [re.sub(r"[^\w]", "", n.split(".")[-1]) for n in head.split(":", 1)[1].split(",") if n.strip()]


types = []  # key, name, kind, namespace, layer, file, bases, lines
for p in files:
    src = text[p]
    if p.endswith(".cs"):
        m = NS.search(src)
        ns = m.group(1) if m else ""
        code, bare = strip(src, "csharp"), strip(src, "csharp", strings=True)
        for d in DECL.finditer(src):
            # From the declaration's own line, so attributes and doc comments above it are left out. Nested types are included.
            size = count(code[d.start():end_of(bare, d.end())])
            kind = {"record struct": "record", "record class": "record"}.get(re.sub(r"\s+", " ", d.group(1)), d.group(1))
            types.append((f"{p}::{d.group(2)}", d.group(2), kind, ns, layer(p), p, base_list(src, d.end()), size))
    elif p.endswith(".razor"):
        name = os.path.splitext(os.path.basename(p))[0]
        inh = re.search(r"^@inherits\s+([\w.]+)", src, re.M)
        types.append((f"{p}::{name}", name, "component", "", layer(p), p, [inh.group(1).split(".")[-1]] if inh else [],
                      count(strip(src, "razor"))))

# The same name declared twice in one file (a nested type, say) shares a key, so only the first counts.
seen, deduped = set(), []
for t in types:
    if t[0] not in seen:
        seen.add(t[0])
        deduped.append(t)
types = deduped

counts = {}
for t in types: counts[t[1]] = counts.get(t[1], 0) + 1
unique = {t[1]: t for t in types if counts[t[1]] == 1 and len(t[1]) >= 4}
# Common words that are also type names are too noisy to count as a reference.
for noisy in ("Index", "Home", "Page", "Error", "Main", "Layout", "Item", "Name", "Node", "Edge", "Link", "Type", "Kind", "Test"):
    unique.pop(noisy, None)

# Folders
folders = {"": "linkbase"}
for p in files:
    d = os.path.dirname(p)
    while d and d not in folders:
        folders[d] = os.path.basename(d)
        d = os.path.dirname(d)


def parent(d): return os.path.dirname(d) if d else None


def w(name, header, rows):
    with open(os.path.join(here, name), "w", newline="", encoding="utf-8") as f:
        cw = csv.writer(f, lineterminator="\n")
        cw.writerow(header)
        cw.writerows(rows)


source_files = [p for p in files if not (p.endswith(".md") and layer(p) == "docs")]
file_lines = {p: count(strip(text[p], language(p))) for p in source_files}

# A folder's lines are those of every source file under it, however deep.
folder_lines = dict.fromkeys(folders, 0)
by_language = {}
for p, n in file_lines.items():
    by_language[language(p)] = by_language.get(language(p), 0) + n
    d = os.path.dirname(p)
    while d:
        folder_lines[d] += n
        d = os.path.dirname(d)
    folder_lines[""] += n

w("folders.csv", ["path", "name", "lines", "parent"],
  [(d or ".", n, folder_lines[d], (parent(d) or ".") if d else "") for d, n in sorted(folders.items())])

w("files.csv", ["path", "name", "language", "layer", "lines", "folder"],
  [(p, os.path.basename(p), language(p), layer(p), file_lines[p], os.path.dirname(p) or ".") for p in source_files])

w("types.csv", ["key", "name", "kind", "namespace", "layer", "lines", "file"],
  [(k, n, kd, ns, ly, size, f) for k, n, kd, ns, ly, f, _, size in types])

# Type IMPLEMENTS Type: only bases that are unique names in the code base. Interfaces and base classes alike.
w("implements.csv", ["type", "base"], sorted({(t[0], unique[b][0]) for t in types for b in t[6] if b in unique and unique[b][0] != t[0]}))

# Type TESTS Type: FooTests tests Foo.
tests = set()
for t in types:
    if t[4] == "tests" and t[1].endswith("Tests"):
        target = unique.get(t[1][:-5])
        if target and target[4] != "tests": tests.add((t[0], target[0]))
w("tests.csv", ["test", "subject"], sorted(tests))

# File USES Type: the file names a type that is defined elsewhere.
ident = re.compile(r"[A-Za-z_]\w+")
uses = set()
for p in source_files:
    if not p.endswith((".cs", ".razor")): continue
    own = {t[1] for t in types if t[5] == p}
    for n in set(ident.findall(text[p])):
        if n in unique and n not in own: uses.add((p, unique[n][0]))
w("uses.csv", ["file", "type"], sorted(uses))

# Docs
by_base = {}
for p in source_files: by_base.setdefault(os.path.basename(p), []).append(p)
docs = [p for p in files if p.endswith(".md") and layer(p) == "docs"]
doc_rows, mentions, covers, doc_links = [], set(), set(), set()
for p in docs:
    src = text[p]
    h = re.search(r"^#\s+(.+)$", src, re.M)
    doc_rows.append((p, h.group(1).strip() if h else os.path.basename(p), src.count("\n") + 1, "history" if "/history/" in p else "current"))
    for tick in re.findall(r"`([^`\n]+)`", src):
        name = re.sub(r"[^\w.]", "", tick.split("(")[0]).split(".")[-1]
        if name in unique: mentions.add((p, unique[name][0]))
        if tick in text and tick != p and tick in source_files: covers.add((p, tick))
        elif "/" not in tick and tick in by_base and len(by_base[tick]) == 1: covers.add((p, by_base[tick][0]))
    for target in re.findall(r"\]\(([^)#\s]+\.md)", src):
        q = os.path.normpath(os.path.join(os.path.dirname(p), target)).replace("\\", "/")
        if q in docs and q != p: doc_links.add((p, q))
w("docs.csv", ["path", "name", "lines", "state"], doc_rows)
w("doc_mentions.csv", ["doc", "type"], sorted(mentions))
w("doc_covers.csv", ["doc", "file"], sorted(covers))
w("doc_links.csv", ["doc", "target"], sorted(doc_links))
print(f"{len(folders)} folders, {len(source_files)} files, {len(types)} types, {len(docs)} docs; "
      f"{len(uses)} uses, {len(mentions)} mentions, {len(covers)} covers")
print(f"{sum(by_language.values()):,} lines of code in source files (no blanks or comment-only lines):")
for name, n in sorted(by_language.items(), key=lambda x: -x[1]):
    print(f"  {name:<12}{n:>8,}")
