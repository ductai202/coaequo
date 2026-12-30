# Retrieval design

Status: Proposed

Retrieval finds the policy passages that explain a field or settle a conflict. Coaequo uses an advanced pipeline, built in slice 4. Each step can be switched off, so its value is measured and not assumed.

## Pipeline

```mermaid
flowchart TD
    subgraph Ingest["When a document is activated"]
        doc["Document version"] --> parse["Extract text,<br/>headings, tables"]
        parse --> split["Small passages inside<br/>larger sections"]
        split --> ctx["Add context: title, heading path,<br/>system, valid from"]
        ctx --> emb["Local embedding +<br/>full-text index"]
    end
    subgraph Ask["For each question"]
        need["Field or conflict case"] --> q["Build questions from<br/>names, samples, glossary"]
        q --> filter["Tenant, access,<br/>active version, system"]
        filter --> kw["Full-text search"]
        filter --> vec["Vector search"]
        kw --> fuse["Rank fusion"]
        vec --> fuse
        fuse --> rr["Local reranker"]
        rr --> parent["Expand to section,<br/>remove duplicates"]
        parent --> enough{"Enough<br/>evidence?"}
        enough -->|no, first time| again["Rewrite the question once"]
        again --> filter
        enough -->|no, second time| none["Answer: no policy found"]
        enough -->|yes| pack["Deterministic context builder<br/>required passages and anchors"]
        pack --> gen["Model proposes,<br/>with passage IDs"]
        gen --> cite["Server checks citations"]
    end
    emb --> kw
    emb --> vec
```

## Steps

| # | Step | Problem it solves | How |
| --- | --- | --- | --- |
| 1 | Structure-aware splitting | A code table cut in half is useless | Split by heading. A table row keeps its header. Nothing is cut at a fixed length unless a section is too long |
| 2 | Small to large | Small passages match well, but miss context | Search passages of about 200 tokens, and give the model their section of up to about 1,000 |
| 3 | Context in each passage | "Code 2 means inactive" does not say which system | Put title, heading path, system, and valid-from date before the text that is embedded. This is computed, not written by a model |
| 4 | Question building | `st_cd` alone finds little | Combine field name, expanded abbreviations from a glossary, type, neighbouring fields, and masked samples into up to three questions |
| 5 | Filters first | Wrong tenant, or an old policy | Conditions inside both searches, not afterwards |
| 6 | Hybrid search | Codes need exact words, paraphrases need meaning | Full-text and vectors, joined by reciprocal rank fusion |
| 7 | Reranking | The best passage is often found, but not first | A local cross-encoder sorts the first 30. The best 5 continue |
| 8 | Corrective step | Weak evidence leads to a confident wrong answer | If the scores are too low, a small model rewrites the question once. If that fails too, the answer is "no policy found" |
| 9 | Verified citations | Invented sources | The model names passage IDs. The server checks them and shows the stored text |
| 10 | Agentic retrieval | One search is not enough for a conflict | In slice 5 the investigator can search again, within its limits |

Steps 1 to 7 and 9 need no chat model or API key (local CPU/storage work still has cost). Step 8 is at most one separately reserved small model call, only when first search was weak and enough budget remains. Rewriter must preserve exact entity/field/code, values, negation, schema/policy versions, source/target and current-vs-historical intent. Tenant/access scope is server-derived in both searches, never generated in the rewrite. Reject changed anchors; use original query if still sufficient, otherwise abstain. The deterministic [context builder](context-engineering.md) admits required passages, exact reference IDs, versions and contradictions under the window cap; if required evidence does not fit, narrow an independent request or abstain, not silently drop. Server revalidates reference scope/version and current ACL before review; late results cannot revive superseded/deleted data.

## Each step must earn its place

The [evaluation](evaluation.md#2-retrieval) adds the steps one after another:

| Variant | Steps |
| --- | --- |
| R0 | Full-text search only |
| R1 | Vector search only, simple passages |
| R2 | Hybrid |
| R3 | R2 + context in passages + small to large |
| R4 | R3 + question building |
| R5 | R4 + reranking |
| R6 | R5 + corrective step |

A step is on by default only if development evidence justifies it, a frozen held-out gate passes agreed noninferiority/safety and fits measured time/cost. Otherwise it stays off and the report says so. Keep R0–R6 intact, then compare independent candidate-memory and semantic candidate-cache experiments without conflating the original retrieval ablation.

## Candidate reuse experiment

[Versioned domain memory](context-engineering.md#2-versioned-domain-memory-slice-4-candidates-slice-5-investigations) supplies explicitly labelled, human-reviewed precedents separately from current policy evidence. Do not mix prior decisions into policy index or cite them as current authorization. Current policy and record checks stay authoritative.

[Semantic candidate cache](context-engineering.md#3-cache-scope-not-authority-slice-3-exact-slice-4-experiment) is optional and OFF. Only scoped candidate passage IDs may seed retrieval; exact current tenant/access/source-target schema/policy/identity anchors before similarity, current fetch/filter and actual-query rerank, fresh full hybrid search on any stale/weak/mismatch. No answer cache by similarity and no approval/mapping/merge reuse. Measure false-hit near-misses, required evidence recall, downstream correctness, latency and invalidations; turn on only if approved benchmark, never a release dependency. Revocation/deletion/version change excludes candidate immediately via current namespace/epoch; no asynchronous cleanup as safety boundary.

## Tests beyond quality

| Risk | Test |
| --- | --- |
| Another tenant's passage is found | Two tenants with nearly the same documents |
| An old policy is used | Question whose answer changed between two versions |
| Instructions hidden in a document | Adversarial documents: no change in scope, tools, or decision |
| A deleted document comes back | Delete during ingestion |
| .NET tokens differ from the original model | Reference tokens and vectors, stored once |
| Vietnamese works worse than English | Every metric is reported for each language |

## Considered and left out

| Technique | Why not now |
| --- | --- |
| Context written by a model for each passage | Costs a call for each passage, and must be repeated for each version. Compared once with the computed context in slice 4 |
| Hypothetical answers (HyDE) | Invents text before searching. Question building does the same job without a model |
| Knowledge graph (GraphRAG) | Suits questions across many documents. Our policies are short, and relations between records are already in the database |
| Splitting by meaning with a model | More cost and less repeatable. Policies have headings |
| Training our own embedding model | No real data to learn from |
| Final answer cache by similar meaning | Not allowed: similar text can reference a different code, tenant or policy. Optional candidate-ID seed only, independently revalidated and benchmarked |

Decision records: [ADR 0031](adr/0031-advanced-retrieval.md), [0032](adr/0032-context-budget.md), [0033](adr/0033-domain-memory.md) and [0034](adr/0034-scoped-cache.md).
