"""Builds the .docx precedents in templates/ from code, so they are reproducible and reviewable in git.

Some merge fields are deliberately split across several runs (e.g. "{{Client." + "Name}}"), because that
is how Word stores text after spell-check or a formatting change. The C# engine must handle it.

Run:  python3 tools/make_templates.py
"""
from pathlib import Path

from docx import Document
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.shared import Pt, RGBColor

OUT = Path(__file__).resolve().parent.parent / "templates"


def base_document():
    doc = Document()
    style = doc.styles["Normal"]
    style.font.name = "Calibri"
    style.font.size = Pt(11)
    return doc


def para(container, *runs, style=None, align=None):
    """runs: plain strings, or (text, {"bold": True, ...}) tuples. Each item becomes a separate w:r."""
    p = container.add_paragraph(style=style) if style else container.add_paragraph()
    for r in runs:
        text, fmt = (r, {}) if isinstance(r, str) else r
        run = p.add_run(text)
        run.bold = fmt.get("bold")
        run.italic = fmt.get("italic")
        if fmt.get("size"):
            run.font.size = Pt(fmt["size"])
        if fmt.get("grey"):
            run.font.color.rgb = RGBColor(0x59, 0x59, 0x59)
    if align:
        p.alignment = align
    return p


def cell_paras(cell, lines):
    """Fills a table cell with one paragraph per line (the first reuses the cell's default paragraph)."""
    cell.paragraphs[0].add_run(lines[0])
    for line in lines[1:]:
        para(cell, line)


def footer(doc, *runs):
    section = doc.sections[0]
    p = section.footer.paragraphs[0]
    for text in runs:
        run = p.add_run(text)
        run.font.size = Pt(8)
        run.font.color.rgb = RGBColor(0x59, 0x59, 0x59)


# --------------------------------------------------------------------------------------------- NDA cover page

def mutual_nda_cover_page():
    doc = base_document()
    para(doc, ("Mutual Non-Disclosure Agreement", {"bold": True, "size": 18}), align=WD_ALIGN_PARAGRAPH.CENTER)
    para(doc, ("Cover Page", {"bold": True, "size": 13}), align=WD_ALIGN_PARAGRAPH.CENTER)
    para(doc,
         "This Mutual Non-Disclosure Agreement (MNDA) is made up of this Cover Page and the Common Paper Mutual NDA "
         "Standard Terms Version 1.0, published at commonpaper.com/standards/mutual-nda/1.0 and incorporated by "
         "reference (Standard Terms). If this Cover Page conflicts with the Standard Terms, this Cover Page prevails.")
    para(doc, "Matter reference: ", ("{{Matter.Ref", {"bold": True}), ("erence}}", {"bold": True}))

    terms = doc.add_table(rows=6, cols=2)
    terms.style = "Table Grid"
    rows = [
        ("Purpose", ["How Confidential Information may be used: {{Nda.Purpose}}"]),
        ("Effective Date", ["{{Nda.EffectiveDate | date}}"]),
        ("MNDA Term", [
            "{{#if Nda.MndaTermYears}}",
            "Expires {{Nda.MndaTermYears}} year(s) from the Effective Date.",
            "{{else}}",
            "Continues until terminated in accordance with the Standard Terms.",
            "{{/if}}",
        ]),
        ("Term of Confidentiality", [
            "{{#if Nda.ConfidentialityPerpetual}}",
            "In perpetuity.",
            "{{else}}",
            "{{Nda.ConfidentialityYears}} year(s) from the Effective Date. Trade secrets stay protected for as long "
            "as they remain trade secrets under applicable law.",
            "{{/if}}",
        ]),
        ("Governing Law and Jurisdiction", [
            "Governing law: the laws of {{Nda.GoverningLaw}}.",
            "Jurisdiction: {{Nda.Jurisdiction}}.",
        ]),
        ("Changes to Standard Terms", ['{{Nda.ChangesToStandardTerms | default:"None."}}']),
    ]
    for row, (label, lines) in zip(terms.rows, rows):
        row.cells[0].paragraphs[0].add_run(label).bold = True
        cell_paras(row.cells[1], lines)

    para(doc, "")
    para(doc, "By signing this Cover Page, each party agrees to enter into this MNDA as of the Effective Date.")

    sig = doc.add_table(rows=7, cols=3)
    sig.style = "Table Grid"
    header = ["", "Party 1", "Party 2"]
    for c, text in zip(sig.rows[0].cells, header):
        c.paragraphs[0].add_run(text).bold = True
    sig_rows = [
        ("Signature", "", ""),
        ("Print Name", "{{Party1.SignatoryName}}", "{{Party2.SignatoryName}}"),
        ("Title", "{{Party1.SignatoryTitle}}", "{{Party2.SignatoryTitle}}"),
        ("Company", "{{Party1.Name}}", "{{Party2.Name}}"),
        ("ABN", "{{Party1.Abn | abn}}", "{{Party2.Abn | abn}}"),
        ("Notice Address", "{{Party1.NoticeAddress}}", "{{Party2.NoticeAddress}}"),
    ]
    for row, values in zip(sig.rows[1:], sig_rows):
        row.cells[0].paragraphs[0].add_run(values[0]).bold = True
        row.cells[1].paragraphs[0].add_run(values[1])
        row.cells[2].paragraphs[0].add_run(values[2])

    footer(doc,
           "Common Paper Mutual Non-Disclosure Agreement (Version 1.0) free to use under CC BY 4.0 "
           "(creativecommons.org/licenses/by/4.0). Cover page modified from the Common Paper Mutual NDA v1.0 and "
           "generated by Precedent DocGen. Ref {{Matter.Reference}}.")
    doc.save(OUT / "mutual-nda-cover-page.docx")


# ---------------------------------------------------------------------- engagement letter + costs disclosure

def engagement_letter():
    doc = base_document()
    header = doc.sections[0].header.paragraphs[0]
    header.add_run("{{Firm.Name}}").bold = True
    header.add_run("  |  ABN {{Firm.Abn | abn}}  |  {{Firm.Address}}")

    para(doc, "{{Matter.Date | date}}")
    para(doc, "")
    para(doc, "{{Client.Name}}")
    para(doc, "{{Client.Address}}")
    para(doc, "")
    para(doc, "Our reference: {{Matter.Reference}}")
    para(doc, "Dear ", "{{Client.Sal", "utation}},")
    para(doc, ("Re: {{Matter.Description}}", {"bold": True}))
    para(doc, "Thank you for instructing ", ("{{Firm.", {"bold": True}), ("Name}}", {"bold": True}),
         ". This letter confirms the scope of our engagement and explains how our costs will be charged.")

    para(doc, "Scope of work", style="Heading 2")
    para(doc, "{{Matter.Scope}}")
    para(doc, "The responsible solicitor is {{Matter.ResponsibleSolicitor}}.")

    para(doc, "Estimate of legal costs", style="Heading 2")
    para(doc, "Our professional fees are charged at {{Costs.HourlyRate | currency}} per hour (excluding GST), in "
              "six-minute units. Based on the information we have now, our estimate is:")

    table = doc.add_table(rows=6, cols=2)
    table.style = "Table Grid"
    table.rows[0].cells[0].paragraphs[0].add_run("Stage").bold = True
    table.rows[0].cells[1].paragraphs[0].add_run("Estimated professional fees").bold = True
    table.rows[1].cells[0].paragraphs[0].add_run("{{#each Costs.Stages}}{{@index}}. {{item.Name}}")
    table.rows[1].cells[1].paragraphs[0].add_run("{{item.EstimatedFees | currency}}{{/each}}")
    totals = [
        ("Total professional fees", "{{Costs.ProfessionalFees | currency}}"),
        ("GST (10%)", "{{Costs.Gst | currency}}"),
        ("Estimated disbursements", "{{Costs.EstimatedDisbursements | currency}}"),
        ("Total estimate (including GST and disbursements)", "{{Costs.TotalEstimate | currency}}"),
    ]
    for row, (label, value) in zip(table.rows[2:], totals):
        row.cells[0].paragraphs[0].add_run(label).bold = True
        row.cells[1].paragraphs[0].add_run(value).bold = True

    para(doc, "")
    para(doc, "{{#if Disclosure.IsFull}}")
    para(doc, "Your rights", style="Heading 2")
    para(doc, "Because our legal costs are likely to exceed $3,000 (excluding GST and disbursements), the Legal "
              "Profession Uniform Law (NSW) requires us to give you this written disclosure. You have the right to:")
    for right in [
        "negotiate a costs agreement with us;",
        "negotiate the billing method (for example, by stage or by task);",
        "receive a bill from us, and to request an itemised bill after receiving a lump sum bill;",
        "be told about any substantial change to the matters disclosed in this letter; and",
        "seek the assistance of the Office of the Legal Services Commissioner (NSW) if you have a dispute about legal costs.",
    ]:
        para(doc, right, style="List Bullet")
    para(doc, "This is our best estimate on the information available today. If it changes significantly, we will "
              "tell you in writing as soon as practicable.")
    para(doc, "{{/if}}")

    para(doc, "{{#if Disclosure.IsStandard}}")
    para(doc, "Costs disclosure", style="Heading 2")
    para(doc, "Because our professional fees are not likely to exceed $3,000 (excluding GST and disbursements), we "
              "enclose the uniform standard costs disclosure form (Legal Profession Uniform General Rules 2015, "
              "Schedule 1, Form 1). If our estimate rises above $3,000, we will give you full written disclosure.")
    para(doc, "{{/if}}")

    para(doc, "{{#unless Disclosure.IsRequired}}")
    para(doc, "Formal costs disclosure is not required for this matter ({{Disclosure.Authority}}). We have still set "
              "out our estimate above so that you know what to expect.")
    para(doc, "{{/unless}}")

    para(doc, "Please sign and return a copy of this letter to confirm your instructions.")
    para(doc, "")
    para(doc, "Yours faithfully,")
    para(doc, "")
    para(doc, "{{Matter.ResponsibleSolicitor}}")
    para(doc, "{{Firm.Name}}")

    footer(doc, "Ref {{Matter.Reference}}  |  Sample precedent generated for a software demonstration. Not legal advice.")
    doc.save(OUT / "engagement-letter-costs-disclosure-nsw.docx")


if __name__ == "__main__":
    OUT.mkdir(exist_ok=True)
    mutual_nda_cover_page()
    engagement_letter()
    print("Templates written to", OUT)
