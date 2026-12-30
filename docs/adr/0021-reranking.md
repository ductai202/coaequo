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
