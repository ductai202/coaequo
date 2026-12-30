# 0031: Advanced retrieval, with a switch for each step

- Status: Proposed
- Date: 2026-12-27
- Needed in: slice 4

## Context

Splitting documents into equal pieces and searching by vector is easy to build. It fails on codes, tables, old versions, and questions without an answer. Those are the normal cases here.

## Decision

- Build the [full pipeline](../rag-design.md): structure-aware splitting, small to large, context in passages, question building, hybrid search, reranking, one corrective step, and verified citations.
- Compute context and questions from data we already have, where that works, instead of asking a model.
- Give each step a switch, and add the steps one after another in the evaluation.
- Rewrite a question at most once. After that, "no policy found" is a correct answer.

## Advantages

- Each step answers a known failure, and the report shows what it brings.
- Most steps are local, repeatable, and free of charge.
- A question without an answer ends openly and not with a guess.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Simple retrieval | A day of work, and few parts | Weak where this domain is difficult. It stays as variant R1 |
| Ready pipeline of a framework | Faster start | The steps, filters, and citations would be hidden, and most mature ones are in Python |
| All techniques, always on | Impressive list | Adds time and errors without proof |
| GraphRAG | Strong for questions across many documents | Policies are short, and the relations between records are already in the database |

Costs that we accept:

- More parts to test and to explain.
- The local reranker is another model file, and needs CPU time for each search.
- Thresholds for "enough evidence" must be set with development cases, and can be wrong for new documents.

## How we check it

Variants R0 to R6 in the retrieval evaluation, in both languages, with time. Steps that bring nothing are switched off.

## Reconsider when

The documents become much larger, or questions need several documents at once.
