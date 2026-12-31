# 0021: A local reranker, kept only if it helps

- Status: Proposed
- Date: 2026-12-27
- Needed in: slice 4

## Context

A second model can sort the found passages again. It often helps, and it always costs time.

## Decision

- Build it as one step of the [retrieval pipeline](../rag-design.md), with a switch.
- Run a small multilingual cross-encoder through the same ONNX setup. First candidate: `mmarco-mMiniLMv2-L12-H384-v1`, about 470 MB. It has an Apache-2.0 license, covers English and Vietnamese, and is published with ONNX files.
- Use `bge-reranker-v2-m3`, about 2.3 GB, only as a comparison. It is too large for a quick start.
- Switch it on by default only if the interval of the improvement excludes zero and the added time stays inside the limit.

## Advantages

- The decision is documented by numbers, also if the answer is no.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Always rerank | A common recommendation | Unproven for a few hundred short policy passages |
| Let the chat model sort | No second model | Costs tokens and is harder to repeat |
| No reranker | Less work, and faster | We would not know what we miss. It stays as variant R4 |

Costs that we accept:

- Another model file to download, and CPU time for each search.
- The step may end up switched off.

## How we check it

Results are published in the slice 4 report.

## Reconsider when

The documents grow or change in kind.

## Retrospective review (2026-12-31; explanatory, not a new decision)

The small cross-encoder and larger comparator are historical candidates, not verified artifacts. Reranking sorts bounded authorized retrieved passages; it cannot retrieve missing evidence or correct a bad ACL/version filter. Always rerank spends CPU and can demote code matches; chat-model sorting spends tokens and worsens reproducibility. R4 without reranking remains the baseline.

Verify pinned artifact/license/hash and cross-encoder pair tokenizer independently of embedding inference: truncation/masks, shape, score tolerance. Incompatible model/tokenizer, load error, timeout or resource limit returns an explicit eligible baseline fallback, never invented scores. Recheck current ACL/version before evidence use ([0046](0046-retrieval-activation-and-immutable-facts.md)).

**Trial:** paired R4/R5 on frozen bilingual cases, including code 9, negation, similar but wrong revision and no-answer. Predeclare practical uplift/confidence, noninferiority on exact codes/no-answer, p95/CPU/RSS and loading bounds under concurrent indexing. Report ranking and fallback outcomes; scope breach or dangerous lost evidence blocks activation even if means improve. R6 corrective retrieval measured separately. **Evidence:** weights, ONNX parity and ranking uplift NOT RUN. Proposed default activation remains pending trial and review; no gain/inconclusive means off.
