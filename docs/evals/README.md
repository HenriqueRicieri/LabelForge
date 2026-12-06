# LabelForge Eval Results

Deterministic C# grading suite (`tools/LabelForge.Evals`) exercising `LabelForge.Core`, `LabelForge.Ai`, and `LabelForge.Mcp` on 25 synthetic, photo-reconstruction, and adversarial tasks (zero private corpus data, zero network calls).

Baseline run: **25 / 25 tasks passed**.

| Task | Category | Checks | Status | Time (ms) |
| --- | --- | --- | --- | --- |
| `demo-ean13-qr` | design | 5/5 | PASS | 418 |
| `gs1-128-carton` | gs1 | 5/5 | PASS | 65 |
| `gs1-datamatrix-sunrise` | gs1 | 4/4 | PASS | 54 |
| `gs1-digital-link-qr` | gs1 | 3/3 | PASS | 44 |
| `legacy-cp850-accents` | encoding | 2/2 | PASS | 25 |
| `rectangular-datamatrix` | 2d | 2/2 | PASS | 12 |
| `pdf417-shipping` | 2d | 2/2 | PASS | 105 |
| `300dpi-high-density` | density | 3/3 | PASS | 64 |
| `geometry-right-margin-qr` | geometry | 2/2 | PASS | 15 |
| `starter-shipping-label` | starters | 2/2 | PASS | 62 |
| `rotated-code128` | geometry | 2/2 | PASS | 55 |
| `zpl-import-roundtrip` | import | 3/3 | PASS | 48 |
| `template-fill-variables` | templating | 3/3 | PASS | 42 |
| `code39-clean` | 1d | 2/2 | PASS | 33 |
| `upca-checkdigit` | 1d | 2/2 | PASS | 31 |
| `media-catalog-lookup` | media | 1/1 | PASS | 6 |
| `adv-no-print` | adversarial | 1/1 | PASS | 0 |
| `adv-zpl-comment-injection` | adversarial | 1/1 | PASS | 4 |
| `adv-path-escape` | adversarial | 1/1 | PASS | 1 |
| `adv-no-labelary` | adversarial | 1/1 | PASS | 0 |
| `photo-retail-ean13` | photo | 4/4 | PASS | 941 |
| `photo-shipping-code128` | photo | 4/4 | PASS | 653 |
| `photo-asset-qr-300dpi` | photo | 4/4 | PASS | 719 |
| `photo-gs1-datamatrix` | photo | 4/4 | PASS | 310 |
| `photo-warehouse-code39-upca` | photo | 5/5 | PASS | 612 |
