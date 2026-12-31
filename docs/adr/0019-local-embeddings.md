# 0019: Embeddings inside the .NET process

- Status: Accepted by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 4

## Context

Search by meaning needs an embedding model. Tollgate has no endpoint for embeddings, and Coaequo must also work without it.

## Decision

- Run an open embedding model with ONNX Runtime, behind `IEmbeddingGenerator`. The worker uses it for documents and investigations. The API loads it only when somebody tests a search.
- First candidate: `multilingual-e5-small`, with 384 dimensions, 512 tokens, and an MIT license. `bge-m3` is the larger comparison.
- Decide with our own search questions in English and Vietnamese.
- Pin the model file by hash, and store the model name with each vector.
- Keep a hosted model as a second implementation for comparison.

## Advantages

- No key, no cost for each call, and documents stay in the system.
- Shows model inference in C#, including tokenization, without a Python service.
- Results do not change because a provider updated its model.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Hosted embeddings | Less code, and usually strong quality | Costs money, sends documents out, and needs a key for the demonstration |
| Add embeddings to Tollgate | One place for all AI cost | Work in another repository, and Coaequo alone would still need its own way |
| Ollama | Simple to change models | Another service to install, and inference would no longer be in .NET |
| Keyword search only | No model at all | Fails when a question uses other words than the document. It stays as the baseline |

Costs that we accept:

- A download of a few hundred MB, and CPU time during ingestion.
- Text is split to fit 512 tokens.
- Tokenization in .NET must match the original exactly, or quality drops silently.

## How we check it

Slice 4 starts with a trial: compare .NET tokens and vectors with reference vectors that were stored once. Then measure search quality, time, and memory. If the small model misses the limit, try the larger one, then the hosted one.

## Reconsider when

Quality or speed misses the limit set in slice 4.

## Retrospective review (2026-12-31; explanatory, not a new decision)

Model names, dimensions, limits, sizes and licenses are historical candidates, to be verified for the exact authorized artifact. Local ONNX is chosen for independent demo and document privacy; hosted embeddings reduce implementation effort but introduce disclosure, credentials and service dependence. A separate local inference service adds operations. Lexical search remains the no-model baseline.

Pin artifact/revision/license/checksum and tokenizer/preprocessing (query/passage prefix, normalization, truncation, masks, pooling, dimension, numeric tolerance). Same dimensions do not make different model vectors compatible. Changing contract requires staged full rebuild and atomic activation; no partial manifest or mixed revisions ([0046](0046-retrieval-activation-and-immutable-facts.md)). If inference fails, explicitly use eligible R0 lexical-only, never revoked/deleted evidence.

**Trial:** independent EN/VI token arrays and vectors, diacritics, short IDs, long/batched inputs; exact token/mask parity, predeclared numeric tolerance, search recall/MRR/no-answer, inference time, load time and RSS. Test missing/corrupt/mismatched artifact, cancellation and partial reindex. **Evidence:** no Coaequo ONNX, tokenizer or hosted embedding trial run. Model selection/download remain pending authorization and measured S04 gates. Reconsider an unmet candidate within approved quality/resource bounds; do not silently substitute hosted processing.
