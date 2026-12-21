"""Python reference implementation of DocxTemplateEngine (same passes, same rules).

Purpose: a test oracle. It runs the C# engine's algorithm on the real templates and samples so the logic
(run-split tokens, nested blocks, repeating rows, Uniform Law thresholds, ABN checksum) can be checked
independently, and it renders sample outputs for the project report. Production code is the C# engine.

Usage: python3 tools/reference_engine.py <template-id> <matter.json> [out.docx]
"""
import copy
import json
import re
import sys
from datetime import datetime
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path

from docx import Document
from docx.oxml.ns import qn

ROOT = Path(__file__).resolve().parent.parent
TOKEN = re.compile(r"\{\{(?P<body>[^{}]+)\}\}")
ATOM = re.compile(r"^(?P<neg>!)?\s*(?P<path>[A-Za-z0-9_.@]+)\s*(?:(?P<op>==|!=|>=|<=|>|<)\s*(?P<lit>.+))?$")
W = [10, 1, 3, 5, 7, 9, 11, 13, 15, 17, 19]


class TemplateValidationError(Exception):
    pass


# ------------------------------------------------------------------ rules (mirror Precedent.Core.Rules)

def abn_valid(abn):
    d = re.sub(r"[ .-]", "", str(abn))
    if len(d) != 11 or not d.isdigit() or d[0] == "0":
        return False
    digits = [int(c) for c in d]
    digits[0] -= 1
    return sum(x * w for x, w in zip(digits, W)) % 89 == 0


def disclosure(fees, commercial, always_full=False):
    if commercial:
        return "NotRequired", "Legal Profession Uniform Law s 170"
    if always_full:
        return "Full", "Legal Profession Uniform Law s 174(1)"
    if fees <= 750:
        return "NotRequired", "Legal Profession Uniform Law s 174(2)"
    if fees <= 3000:
        return "Standard", "Legal Profession Uniform General Rules 2015, Sch 1, Form 1"
    return "Full", "Legal Profession Uniform Law s 174(1)"


def enrich(matter, enrichers):
    errors = []
    if "abn" in enrichers:
        def walk(node, path):
            if isinstance(node, dict):
                for k, v in node.items():
                    p = f"{path}.{k}" if path else k
                    if k.lower() == "abn" and not isinstance(v, (dict, list)):
                        if not abn_valid(v):
                            errors.append(f"{p}: '{v}' is not a valid ABN (fails the ABR checksum).")
                    else:
                        walk(v, p)
            elif isinstance(node, list):
                for i, v in enumerate(node):
                    walk(v, f"{path}.{i}")
        walk(matter, "")
    if "costs-disclosure" in enrichers:
        costs = matter["Costs"]
        fees = sum(Decimal(str(s["EstimatedFees"])) for s in costs["Stages"])
        disb = Decimal(str(costs.get("EstimatedDisbursements", 0)))
        gst = (fees * Decimal("0.10")).quantize(Decimal("0.01"), ROUND_HALF_UP)
        costs.update(ProfessionalFees=fees, Gst=gst, TotalEstimate=fees + gst + disb, EstimatedDisbursements=disb)
        kind, authority = disclosure(fees, bool(matter.get("Client", {}).get("IsCommercialOrGovernment")),
                                     bool(matter.get("Firm", {}).get("AlwaysGiveFullDisclosure")))
        matter["Disclosure"] = dict(Type=kind, Authority=authority, IsRequired=kind != "NotRequired",
                                    IsStandard=kind == "Standard", IsFull=kind == "Full")
    return errors


# ------------------------------------------------------------------ values

def resolve(path, root, item=None, index=-1):
    if path == "@index":
        return (index + 1, True) if index >= 0 else (None, False)
    if path == "item":
        return item, item is not None
    cur, rest = (item, path[5:]) if path.startswith("item.") else (root, path)
    for seg in rest.split("."):
        if isinstance(cur, dict):
            match = next((k for k in cur if k.lower() == seg.lower()), None)  # case-insensitive, like the C# options
            if match is None:
                return None, False
            cur = cur[match]
        elif isinstance(cur, list) and seg.isdigit() and int(seg) < len(cur):
            cur = cur[int(seg)]
        else:
            return None, False
    return cur, cur is not None


def display(v):
    if v is None:
        return ""
    if isinstance(v, bool):
        return "Yes" if v else "No"
    if isinstance(v, Decimal):
        return format(v.normalize(), "f")
    return str(v)


def truthy(v):
    if v is None:
        return False
    if isinstance(v, bool):
        return v
    if isinstance(v, (int, float, Decimal)):
        return v != 0
    if isinstance(v, str):
        return v.strip() != "" and v.lower() != "false"
    if isinstance(v, list):
        return len(v) > 0
    return True


def apply_filters(v, filters):
    text = display(v)
    for f in filters:
        name, _, arg = f.partition(":")
        name, arg = name.strip(), arg.strip().strip('"') or None
        if name == "currency":
            d = Decimal(str(v)).quantize(Decimal("0.01"), ROUND_HALF_UP)
            text = ("-" if d < 0 else "") + "$" + f"{abs(d):,.2f}"
        elif name == "date":
            text = datetime.fromisoformat(text).strftime("%-d %B %Y")
        elif name == "abn":
            d = re.sub(r"[ .-]", "", text)
            text = f"{d[:2]} {d[2:5]} {d[5:8]} {d[8:]}" if len(d) == 11 else text
        elif name == "upper":
            text = text.upper()
        elif name == "default":
            text = text if text.strip() else (arg or "")
        else:
            raise ValueError(f"Unknown filter {name}")
    return text


def evaluate(expr, root):
    def atom(a):
        m = ATOM.match(a.strip())
        v, _ = resolve(m["path"], root)
        if not m["op"]:
            r = truthy(v)
        else:
            lit, op = m["lit"].strip(), m["op"]
            if lit.startswith('"'):
                eq = display(v).lower() == lit.strip('"').lower()
                r = eq if op == "==" else not eq
            else:
                n, x = Decimal(lit), Decimal(str(v))
                r = {"==": x == n, "!=": x != n, ">": x > n, ">=": x >= n, "<": x < n, "<=": x <= n}[op]
        return not r if m["neg"] else r
    return any(all(atom(a) for a in o.split("&&")) for o in expr.split("||"))


def parse(body):
    body = body.strip()
    for prefix, kind in (("#if ", "if"), ("#unless ", "unless"), ("#each ", "each")):
        if body.startswith(prefix):
            return kind, body[len(prefix):].strip(), []
    if body == "else":
        return "else", "", []
    if body in ("/if", "/unless"):
        return "end", "", []
    if body == "/each":
        return "endeach", "", []
    parts = body.split("|")
    return "field", parts[0].strip(), [p.strip() for p in parts[1:] if p.strip()]


# ------------------------------------------------------------------ XML passes

def texts(el):
    return list(el.iter(qn("w:t")))


def text_of(el):
    return "".join(t.text or "" for t in texts(el))


def marker(el):
    if el.tag != qn("w:p"):
        return None
    t = text_of(el).strip()
    m = TOKEN.fullmatch(t)
    if not m:
        return None
    kind, expr, _ = parse(m["body"])
    return (kind, expr) if kind in ("if", "unless", "else", "end") else None


def process_blocks(root, data):
    for container in [root, *root.iter(qn("w:tc"))]:
        while True:
            kids = list(container)
            stack, else_of, done = [], {}, False
            for i, k in enumerate(kids):
                mk = marker(k)
                if not mk:
                    continue
                if mk[0] in ("if", "unless"):
                    stack.append(i)
                elif mk[0] == "else":
                    else_of[stack[-1]] = i
                elif mk[0] == "end":
                    s = stack.pop()
                    kind, expr = marker(kids[s])
                    cond = evaluate(expr, data)
                    cond = not cond if kind == "unless" else cond
                    e = else_of.get(s, -1)
                    remove = {s, i}
                    if e >= 0:
                        remove.add(e)
                        remove |= set(range(e + 1, i) if cond else range(s + 1, e))
                    elif not cond:
                        remove |= set(range(s + 1, i))
                    for j in remove:
                        container.remove(kids[j])
                    done = True
                    break
            if not done:
                assert not stack, "unclosed block"
                break
        if container.tag == qn("w:tc") and container.find(qn("w:p")) is None:
            container.append(copy.deepcopy(root.makeelement(qn("w:p"), {})))


def replace_tokens(p, fn):
    search_from = 0
    while True:
        ts = texts(p)
        if not ts:
            return
        starts, combined = [], ""
        for t in ts:
            starts.append(len(combined))
            combined += t.text or ""
        m = TOKEN.search(combined, search_from)
        if not m:
            return
        rep = fn(parse(m["body"]), m.group(0))
        if rep is None:
            search_from = m.end()
            continue
        idx, end, inserted = m.start(), m.end(), False
        for t, ns in zip(ts, starts):
            val = t.text or ""
            ne = ns + len(val)
            if ns >= end:
                break
            if ne <= idx:
                continue
            ls, le = max(idx, ns) - ns, min(end, ne) - ns
            t.text = val[:ls] + ("" if inserted else rep) + val[le:]
            t.set("{http://www.w3.org/XML/1998/namespace}space", "preserve")
            inserted = True
        search_from = idx + len(rep)


def merge(scope, data, missing, item_scope=False, item=None, index=-1):
    def fn(tok, raw):
        kind, expr, filters = tok
        if kind in ("each", "endeach"):
            return "" if item_scope else None
        if kind != "field":
            raise ValueError(f"{raw} must be alone in its paragraph")
        is_item = expr == "@index" or expr == "item" or expr.startswith("item.")
        if not item_scope and is_item:
            return None
        v, ok = resolve(expr, data, item, index)
        if ok or any(f.startswith("default") for f in filters):
            return apply_filters(v, filters)
        missing.add(expr)
        return f"[MISSING: {expr}]"
    for p in list(scope.iter(qn("w:p"))):
        replace_tokens(p, fn)


def process_rows(root, data, missing):
    for row in list(root.iter(qn("w:tr"))):
        each = next((parse(m["body"]) for m in TOKEN.finditer(text_of(row)) if parse(m["body"])[0] == "each"), None)
        if not each:
            continue
        items, ok = resolve(each[1], data)
        anchor = row
        if ok and isinstance(items, list):
            for i, it in enumerate(items):
                clone = copy.deepcopy(row)
                merge(clone, data, missing, True, it, i)
                anchor.addnext(clone)
                anchor = clone
        else:
            missing.add(each[1])
        row.getparent().remove(row)


def generate(template_id, matter, strict=True):
    catalog = {t["id"]: t for t in json.loads((ROOT / "templates/catalog.json").read_text())}
    desc = catalog[template_id]
    data = copy.deepcopy(matter)
    errors = enrich(data, desc["enrichers"])
    if errors:
        raise TemplateValidationError(errors)
    doc = Document(ROOT / "templates" / desc["file"])
    roots = [doc.element.body]
    for s in doc.sections:
        roots += [s.header._element, s.footer._element]
    missing = set()
    for r in roots:
        process_blocks(r, data)
        merge(r, data, missing)
        process_rows(r, data, missing)
    if strict and missing:
        raise TemplateValidationError(sorted(missing))
    return doc, sorted(missing), data


def all_text(doc):
    parts = [p.text for p in doc.paragraphs]
    for t in doc.tables:
        for row in t.rows:
            parts.append(" | ".join(c.text for c in row.cells))
    for s in doc.sections:
        parts += [p.text for p in s.header.paragraphs] + [p.text for p in s.footer.paragraphs]
    return "\n".join(parts)


if __name__ == "__main__":
    tid, matter_path = sys.argv[1], sys.argv[2]
    doc, missing, _ = generate(tid, json.loads(Path(matter_path).read_text()))
    if len(sys.argv) > 3:
        doc.save(sys.argv[3])
    print(all_text(doc))
