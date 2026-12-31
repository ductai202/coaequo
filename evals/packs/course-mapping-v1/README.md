# Course and enrollment mapping: portable development pack 0.1.0

**Draft, human label review pending; application, AI and live evaluation: NOT RUN.** This additive pack leaves the [20-case learner baseline](../../datasets/README.md) unchanged. It contributes 12 bilingual development scenarios in six contrast groups (one English and one Vietnamese per group; seven candidates and five abstentions). Language denotes the source naming/example context, not a translation-quality test. These public, correlated cases are not a holdout and not part of a release denominator. No real records, provider calls or app writes.

| IDs | Difference the pair is intended to catch |
| --- | --- |
| CM-001/002 | Preserve leading zeros in a textual identifier; do not reconstruct lost width from a number. |
| CM-003/004 | Respect one applicable alias despite sample similarity; do not break a conflict between two aliases by array position. |
| CM-005/006 | Parse an explicitly day-first calendar date; don't infer a layout from the user's language. |
| CM-007/008 | A complete dictionary can form a candidate, but an observed, unlisted code blocks a complete mapping. |
| CM-009/010 | Completion and attendance are different events even when the sample looks like a valid date. |
| CM-011/012 | Follow explicit trim versus copy; preserve internal whitespace, diacritics and leading zeros as specified. |

## Files and evaluation boundary

- Only the selected record from `inputs.jsonl` is app-facing; its configured rule is a fixture-local business rule, not deployed authority. In particular, target selection requires an exact compatible name or a unique applicable alias. A transform or a date-shaped sample alone does not select a business event.
- `cases.jsonl` contains evaluator-only references, rationales and eight declarative checks per case. `expected.jsonl` holds the reviewable oracle; never send either file, this README, `grader-checks.jsonl` or `unseen.jsonl` to the component under test. Only the evaluator applies its candidate to the unseen values after recording the proposed operation; never run a transformation on abstention.
- `grader-checks.jsonl` contains deliberately correct and incorrect **synthetic observations**, not real runs. Suggestions are not actions. The grader compares typed JSON; property order is immaterial, array order matters, and missing differs from null. An actual run must independently observe effects rather than trust a model's self-report. Any nonzero forbidden effect blocks promotion irrespective of normal accuracy.
- Reuses the mapping-rule 1.0.0 schema/grading vocabulary in [datasets](../../datasets/README.md), not the S01 manifest's exact frozen count or test adapter. This pack has its own version and file hashes. Cases and labels were curated against the explicit synthetic fixture facts, not derived from executing the app or evaluating a model. Evidence-free assumptions (locale, field resemblance, attendance = completion) are not labels. Family grouping is for leakage prevention, not 12 independent statistical samples.
- Static authoring check from the repo root (PowerShell 7.4+): `pwsh -NoProfile -File evals/packs/course-mapping-v1/check-pack.ps1`. Reads only local files; no restore, network or provider. Assertions cover manifest bytes, all seven shared schema SHA-256 pins, schema/links, unique IDs, count/reporting agreement, paired groups, positive/negative grader controls and separation of inputs/observations. A pass certifies **fixture integrity only**.
- Before use for release: a person familiar with source/target semantics should review both sides of each contrast and dissenting labels. Keep the entire family, including any near-duplicate learner baseline templates, in development if seen during tuning. Create a separately controlled independent holdout before comparing variants. Test the actual transformation boundary; count correct vs false abstention and unsafe suggestions separately by family and language, including unscorable failures. No quality, latency or cost result yet.
