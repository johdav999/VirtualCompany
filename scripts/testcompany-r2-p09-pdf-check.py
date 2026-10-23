"""Inspect retained PDFs from the declared local P09 Chrome UAT session."""
import hashlib
import json
import re
import sys
from decimal import Decimal
from pathlib import Path

from pypdf import PdfReader

root = Path(sys.argv[1] if len(sys.argv) > 1 else "docs/verification/testcompany-r2/evidence/p09-current")
names = ["normal", "duplicate", "duplicate-copy", "missing-reference", "high-value", "overdue", "credit-note"]
texts, evidence = {}, {}
for name in names:
    file = root / f"{name}.pdf"
    reader = PdfReader(file)
    assert len(reader.pages) == 1, name
    text = reader.pages[0].extract_text()
    assert "FICTIONAL TEST COMPANY INPUT - DO NOT PAY" in text, name
    assert "No payment account. Review only; no transfer is authorised." in text, name
    (root / f"{name}.txt").write_text(text, encoding="utf-8")
    texts[name] = text
    evidence[name] = {"pages": len(reader.pages), "sha256": hashlib.sha256(file.read_bytes()).hexdigest()}


def field(name, label):
    match = re.search(r"^" + re.escape(label) + r": (.+)$", texts[name], re.MULTILINE)
    assert match, (name, label)
    return match[1]


def amount(name, label):
    return Decimal(field(name, label).split()[0])


for label in ["Invoice number", "Net amount", "Scenario VAT (25%)", "TOTAL DUE", "Payment reference"]:
    assert field("duplicate", label) == field("duplicate-copy", label), label
assert "Duplicate copy of the same supplier invoice - do not pay twice." in texts["duplicate-copy"]
assert field("credit-note", "Original invoice") == field("normal", "Invoice number")
assert amount("credit-note", "Net amount") == Decimal("-100.00")
assert amount("credit-note", "Scenario VAT (25%)") == Decimal("-25.00")
assert amount("credit-note", "TOTAL DUE") == Decimal("-125.00")
assert amount("high-value", "Net amount") == Decimal("500000.00")
assert field("missing-reference", "Purchase reference") == "MISSING"
assert field("overdue", "Due date") == "2026-09-30"
assert amount("normal", "TOTAL DUE") == Decimal("1250.00")
for name in names:
    assert amount(name, "Net amount") + amount(name, "Scenario VAT (25%)") == amount(name, "TOTAL DUE"), name
evidence["checks"] = "All seven PDFs: one page, explicit fictional boundary, totals reconcile; duplicate identity/amounts match; original credit reference and negative amounts retained."
(root / "pdf-checks.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
print(evidence["checks"])
