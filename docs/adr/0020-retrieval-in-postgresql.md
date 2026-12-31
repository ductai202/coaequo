# 0020: Hybrid search in PostgreSQL

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 4

## Context

Questions contain codes such as `st_cd`, which need exact words, and paraphrases, which need meaning. Access rules must apply to both.

## Decision

- Combine full-text search and pgvector with reciprocal rank fusion, in one SQL query.
- Filter tenant, access, and active version inside both searches.
- Compare vectors exactly at first. Add an HNSW index with iterative scans only when measured time requires it.

## Advantages

- One database, one transaction, one access model.
- A deleted document disappears from search in the same commit.
- Exact comparison has no loss from filtering, which approximate indexes can have.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Separate vector database | Scales further, with more search features | A second copy of the data to secure, delete from, and keep in step |
| Vector search only | Simpler | Weak for short codes |
| Vector store abstraction of .NET | Portable | We could not confirm hybrid search for PostgreSQL. One readable SQL query is enough |

Costs that we accept:

- Vietnamese has no dedicated full-text configuration in PostgreSQL. We use the simple one with unaccented text, and measure it.
- Exact comparison gets slower as documents grow.

## How we check it

Compare keyword, vector, and hybrid search with the same questions. Record the time at 1,000, 10,000, and 100,000 passages.

## Reconsider when

Search passes its time limit with an index.

## Retrospective review (2026-12-31; explanatory, not a new decision)

One authoritative store simplifies transactional policy revision, deletion and authorization; it does not guarantee search correctness. Separate vector storage might reduce measured search load but creates synchronization and deletion boundaries. Exact vector, lexical and hybrid comparisons establish a ground truth for later ANN filtered-recall trials.

[0046](0046-retrieval-activation-and-immutable-facts.md) refines activation: complete pinned chunk/vector manifest before CAS, epoch invalidation and eligibility checks. Scope tenant/ACL/version/model compatibility inside both branches before ranking; RRF cannot reintroduce excluded passages. If vectors fail after activation, R0 lexical-only uses complete eligible Active revisions, not a partial candidate. Retention still applies.

**Trial:** real PG18 compatible pgvector app image and disposable fixture, clean/additive upgrade (not target DB), migrator-only extension install, SQL/RLS with same terms across tenants, superseded/revoked/partially indexed policies and no-answer. Compare exact lexical/vector/hybrid on bilingual passage cases with recall/MRR, answerability, p50/p95, CPU/RSS. Test ANN only after an agreed exact-search budget is exceeded; verify filtered recall and resource trade-off. **Evidence:** S01 proves plain PostgreSQL row workflows, not pgvector readiness or passage performance. S04 NOT RUN. Reconsider store/index only on measured passage-search bottleneck, not a learner-row benchmark.
