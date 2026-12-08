# Inverse relationship names: plan

> **Design record.** Written to decide how to build this, and not kept up to date. For how it works now, read [models](../models.md#the-model-file) and
> [the reference](../reference.md#8-the-model-editor).

Status: built. Written 2026-12-07, before the work.

## The question

A person `WORKS_FOR` a company. Can the company be read as `EMPLOYS` its people? What do ontology and knowledge-graph
tools do about it, and what should Linkbase do?

## What Linkbase does today

A link is stored once, as a directed row in `node_link` (`source_id`, `rel_type`, `target_id`). Everything that reads
links already follows it from both ends: a record's page lists incoming links in groups headed `← WORKS_FOR`, Explore's
menu counts and pattern builder offer `← WORKS_FOR`, the trace shows `← WORKS_FOR`, the link dialog can add one from either
end, and the read API reports `direction: "in"`.

So the gap is the **name**, not the data. The company's page says `← WORKS_FOR` when a reader expects `EMPLOYS`.

## What other tools do

Research was from each tool's own documentation or specification. Pages were not re-fetched on the day of writing, so
check a link before quoting it.

| Tool or standard | How an inverse is handled | Source |
|---|---|---|
| OWL 2 | `owl:inverseOf` (an inverse object property) states that two properties are inverses. One triple is asserted; a reasoner infers the other. | [OWL 2 Structural Specification, §9.2.2](https://www.w3.org/TR/owl2-syntax/#Inverse_Object_Properties) |
| SKOS | Inverse pairs are named and declared (`broader`/`narrower`, `related` is symmetric). | [SKOS Reference, §8](https://www.w3.org/TR/skos-reference/) |
| Wikidata | A property can name its inverse property (P1696). Some pairs, such as parent and child, are stored both ways and kept in step by bots and constraint reports, which is the cost of storing both. | [Property:P1696](https://www.wikidata.org/wiki/Property:P1696) |
| Neo4j and property graphs | An edge has one direction and one type. Both ends can traverse it, and a query says which way: `(c)<-[:WORKS_FOR]-(p)`. No inverse name exists. | [Cypher manual, patterns](https://neo4j.com/docs/cypher-manual/current/patterns/) |
| Airtable | A linked-record field creates a paired field in the other table, named by the user. The two are views of one set of links. | [Linked record fields](https://support.airtable.com/docs/linked-record-fields) |
| Notion | A two-way relation adds a property on the other database, with its own name. | [Relations and rollups](https://www.notion.com/help/relations-and-rollups) |
| Palantir Foundry | A link type has a name and cardinality on each side, such as one-to-many, and both sides are usable in queries and the UI. | [Link types](https://www.palantir.com/docs/foundry/object-link-types/link-types-overview/) |
| Protégé | The property editor has an "inverse of" field per object property. | [Protégé documentation](https://protege.stanford.edu/) |

## What they agree on

1. **Store the relationship once.** OWL asserts one triple; Airtable and Notion pair two names over one set of links.
   Wikidata's stored-both-ways pairs are the cautionary case: they drift and need bots to repair them.
2. **The inverse is a name on the definition**, not a second relationship and not more rows.
3. **Both ends use it the same way**: shown on the other record's page, searchable, filterable.
4. **A relationship may be its own inverse** (symmetric): `MARRIED_TO`, `SKOS related`.
5. **Inference stays optional.** Reasoners infer inverse triples, but the tools people use to edit a graph mostly just
   show the other end under its own name.

## Decision

Add an optional **inverse name** to a relationship definition, used wherever a link is read from its target end.

- It is a name only. No rows are added, so `link_definition.links`, history, undo, import and the change recorder are
  unaffected.
- It follows the relationship's name, not the pair of types: `WORKS_FOR` has one inverse across the model. A model
  that needs two inverses for one name should use two names. This keeps a record page's incoming groups, which group by
  name, unambiguous.
- Without one, nothing changes: `← WORKS_FOR`.
- A relationship that names itself as its inverse is symmetric. Its two ends read the same, shown as `REL ↔`.
- Reading is the point, so patterns and Ask still use the stored name. The inverse is shown, and accepted where a
  relationship is picked from the other end, but the stored name stays canonical.

Not doing: inferred links, a second stored row, or an inverse name per pair of types.

## Rules

- An inverse name is capitals, digits and underscores, like a relationship name.
- A name can't be both: an inverse can't equal another relationship's name or another relationship's inverse.
  (Its own name is allowed: that is symmetric.) So a new or renamed relationship can't take a name already used as an
  inverse.
- Every definition of the same relationship name that sets an inverse must set the same one. Those that leave it out
  take it.
- A rename takes the inverse with it, unless other definitions still use the old name.

## Work

1. `link_definition.inverse` (nullable text) and a migration (run `model migrate`).
2. Model file: `relationships[].inverse`, validated, and written by the loader to every definition of that name.
3. Model editor: an *Inverse name* field on the add and edit relationship dialogs; set through
   `ModelEditor.SetRelationshipRulesAsync`, which the audit trail already covers.
4. Reading: one helper, `RelationshipNames`, and a lookup from a relationship name to its inverse. The record page, Explore's menu and
   pattern builder, the trace, the link dialog and the API show it.
5. Docs: `requirements.md` (DAT-11), `models.md`, `schema.md`, `reference.md`, the in-app guide.
6. Tests: model file validation, loader, editor, record page, and a database test across both ends.
