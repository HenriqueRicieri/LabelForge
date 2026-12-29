# One-technician troubleshooting trial

Measure the time to find, correct and verify a shipping label in Designer
and with an MCP client. Use synthetic files only. Keep printing off and
keep customer data out of the client. A client can send what it reads to
an external service even when the server runs locally.

## Prepare the session

Use one Windows machine and one revision for Designer, the
[MCP server](../../README.md#offline-mcp-server-and-ai-assistant) and
the checker. From the repository root with the .NET 10 SDK, run

```powershell
$trial = Join-Path $env:TEMP ("lf-trial-" + [guid]::NewGuid())
dotnet run --project tools/LabelForge.Evals -c Release -- --trial prepare $trial
```

The organizer keeps `reference` and `worksheet.csv`. Each reference
contains the original, approved ZPL, unchanged fields, expected Code 128
payload and visible ink bounds in the offline preview (x, y, width,
height in dots). Ink can start a few dots away from the field origin.
Preparing an existing folder fails to protect prior work.

Give the technician only the current `work` subfolder. Run the four
cases in order with a fresh session for each. Cases 01 and 02 form one
pair, 03 and 04 the other. Reversing the order in the second pair helps
limit practice effects.

| Case | Approach | Files visible to the technician |
| --- | --- | --- |
| 01 | Designer alone | `work/01` |
| 02 | MCP and Designer | `work/02` |
| 03 | MCP and Designer | `work/03` |
| 04 | Designer alone | `work/04` |

For cases 02 and 03, configure the client to launch `LabelForge.Mcp.exe`
over stdio with just `--root` and the absolute path of that one subfolder
as separate arguments. Disable other file tools and leave `--attach` off.
Record the build, client and model used. Skip any client that cannot be
limited to the test materials.

## Run and score each case

1. Record setup time separately, including client connection. Start
   diagnosis when the technician reads `ticket.txt`. Have them identify
   the field and record the cause before changing anything.
2. Time correction through saving `result.lfl` alongside `input.lfl`.
   In Designer use **Save As**. Position inputs accept dots or cm
   (8 dots/mm means 80 dots/cm). With MCP, review the proposed change,
   use `edit_label` with `save: false` and save the reviewed copy with
   `save_label`. Never overwrite the input.
3. Time review through reopening the saved copy in Designer, checking the
   preview and barcode against the ticket, and running the independent
   check below. Replace `01` with the current case. Omit the case number
   to check the whole folder.

```powershell
dotnet run --project tools/LabelForge.Evals -c Release --no-build -- --trial verify $trial 01
```

The checker regenerates the references and checks the input and ticket
for byte changes. It compares the entire saved model, including IDs, names
and print settings, then checks the exported ZPL, preview ink bounds and
offline barcode decode. Exit codes are `0` for pass, `1` for a mismatch,
missing file or execution error and `2` for invalid arguments. A successful
decode only establishes readability in the offline bitmap.

Record all attempts in `worksheet.csv`. Include time spent on retries in
the relevant phase. Count prompts, retries and unintended edits (even if
undone). Record the cause and verdict, including failed cases. Compare
diagnosis + correction + review within each pair and report setup separately.

## Check live edits separately

Use a fresh disposable copy, enable **Tools > Allow AI control** in the
test Designer and add `--attach` to the confined server. Confirm the test
window and read `get_open_label`. Review a proposed change, edit the
document manually and submit the proposal with the earlier `epoch`.
It must be refused without changing the label. Undo the manual edit,
read the label again and review the new proposal. Apply it with the fresh
epoch and a new `idempotency_key`. Confirm that one undo restores the
original. An identical retry while cached must return `replayed: true`
without reapplying the edit. Re-read the document and disable AI control.

Consider a larger trial only if both assisted cases save time through
verification, every output is correct, the originals survive, there are
no unintended edits and the live checks pass. Document where assistance
helped or slowed the technician down. One session cannot establish general
productivity gains.

CI exercises `--trial self-check` with a local MCP server and temporary
files. It checks accepted corrections and rejected changes without a
model, printer or human timing data.
