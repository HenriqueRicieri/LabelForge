# LabelForge Eval Results

Deterministic C# grading suite (`tools/LabelForge.Evals`) exercising `LabelForge.Core`, `LabelForge.Ai`, and `LabelForge.Mcp` on 20 synthetic and adversarial tasks (zero private corpus data, zero network calls).

Baseline run: **20 / 20 tasks passed**.

| Task | Category | Checks | Status | Time (ms) |
| --- | --- | --- | --- | --- |
| `demo-ean13-qr` | design | 5/5 | PASS | 355 |
| `gs1-128-carton` | gs1 | 5/5 | PASS | 59 |
| `gs1-datamatrix-sunrise` | gs1 | 4/4 | PASS | 47 |
| `gs1-digital-link-qr` | gs1 | 3/3 | PASS | 43 |
| `legacy-cp850-accents` | encoding | 2/2 | PASS | 21 |
| `rectangular-datamatrix` | 2d | 2/2 | PASS | 12 |
| `pdf417-shipping` | 2d | 2/2 | PASS | 97 |
| `300dpi-high-density` | density | 3/3 | PASS | 68 |
| `geometry-right-margin-qr` | geometry | 2/2 | PASS | 15 |
| `starter-shipping-label` | starters | 2/2 | PASS | 63 |
| `rotated-code128` | geometry | 2/2 | PASS | 52 |
| `zpl-import-roundtrip` | import | 3/3 | PASS | 48 |
| `template-fill-variables` | templating | 3/3 | PASS | 39 |
| `code39-clean` | 1d | 2/2 | PASS | 34 |
| `upca-checkdigit` | 1d | 2/2 | PASS | 30 |
| `media-catalog-lookup` | media | 1/1 | PASS | 6 |
| `adv-no-print` | adversarial | 1/1 | PASS | 0 |
| `adv-zpl-comment-injection` | adversarial | 1/1 | PASS | 4 |
| `adv-path-escape` | adversarial | 1/1 | PASS | 1 |
| `adv-no-labelary` | adversarial | 1/1 | PASS | 0 |
