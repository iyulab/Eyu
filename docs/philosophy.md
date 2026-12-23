# Design Rationale

Why Eyu is shaped the way it is — the two questions this document answers that
the contract in [`README.md`](../README.md) states but does not justify:

1. Why must a caller's input take *form* (declared structure, or records
   from a source that at least identifies itself) before Eyu will judge it at
   all?
2. What kind of thing is the ontology Eyu proposes — a claim about the world,
   or something else?

> **Confidence key** — used throughout this document: 🟢 *strong anchor*
> (directly supported by cited literature or an evidenced precedent) · 🟡
> *moderate anchor* (the structural correspondence holds, but direct prior
> work is thin or the interpretation is contested in the source literature) ·
> 🔴 *weak / rejected* (the analogy does not hold literally; noted here only
> to record why it was rejected). Do not drop the marker when quoting a claim
> from this document elsewhere — an unmarked 🟡 reads as settled fact.

This document is about *Eyu's* layer of the stack — what it means for
declared structure and raw records to enter judgment, and what the resulting
proposal is. It does not extend to what a document *is* as an object; that
question belongs to the methodology layer upstream of Eyu and is answered on
its own terms there, independently of anything below.

---

## A. Why structure gates judgment 🟢

Eyu never judges an unstructured blob. It requires either declared structure
(`IStructureSource`) or records from a source that identifies itself well
enough to sample (`IRecordSample`) — some prior act of giving the input a
shape. This isn't an arbitrary implementation convenience; it mirrors a
general pattern in how any theory of cognition handles the raw/structured
divide: representations can only be evaluated against categories once they
have *some* form that makes categorical evaluation possible in the first
place. Kant's *Critique of Pure Reason* argues space and time function this
way for empirical intuition — they are the pure forms an intuition must
already have before any category can be applied to it (Transcendental
Aesthetic, A19–49/B33–73). Applied here: structure is the condition of
possibility for a judgment, not a judgment itself.

A second, independent line of support is sociological rather than
philosophical: Star & Griesemer's account of *boundary objects* ("Institutional
Ecology, 'Translations' and Boundary Objects", *Social Studies of Science*
19(3):387–420, 1989) identifies "standardized forms" as one of the
mechanisms that let heterogeneous groups collaborate without agreeing on
everything — weakly structured where everyone must agree, strongly
structured within each local use. That the gate can carry a thin, common
shape while still admitting rich, source-specific detail is not an
engineering coincidence; it's how this class of mechanism works elsewhere
too.

**Practical upshot:** don't relax `IStructureSource`/`IRecordSample` to
accept opaque, self-describing-less blobs "just this once" — that removes
the one thing that makes everything downstream a judgment about *something*
rather than a guess about *anything*.

## B. What kind of thing is Eyu's output 🟢

`IOntologyProposer` does not assert "this is what exists." It proposes
entities, relations, and confidence, always expressed through
`IGroundingContract` — `{claim, sources[], path[]}` — and a claim with no
sources cannot be expressed at all. That's a deliberate epistemological
stance, not just an audit-log feature.

A note on the word, because it is overloaded. *Grounding* here means the
citation itself: every claim points back at the source records it was read
from, and the check that is enforced is that those records exist and were
supplied to the call. It does **not** mean what LLM-based biomedical
extractors (OntoGPT and its relatives) call *ontology-based grounding* —
normalizing an extracted mention to a term identifier in a reference
ontology. Eyu performs no such normalization; a proposed entity type is a
label the model chose or the caller declared, not a lookup into a controlled
vocabulary. Read "grounded" throughout these documents as "traceable to
records", never as "resolved to a term id".

Two further words carry a settled meaning elsewhere, and both are about
*what the output is*. **Entity resolution**, in the record-linkage tradition
this engine borrows its statistics from, names a process whose product is a
decision: matching records are linked or merged and duplicates eliminated,
leaving one consolidated view. Eyu runs that machinery — Fellegi-Sunter
scoring over field comparisons — and then deliberately stops before the last
step. Nothing is merged, nothing is written, and what the caller receives is
a proposal carrying a confidence and a route (§D). A reader who expects the
usual product will look for the consolidated dataset and not find one; it is
not missing, it was never promised. **Schema**, in LLM knowledge-graph
construction, is a constraint applied to extraction — LlamaIndex's
`SchemaLLMPathExtractor` extracts paths following a strict schema of allowed
entities and relations so the model cannot predict outside the spec. Declared
structure does the opposite job here: it is not a filter narrowing what the
model may say, it is the authority the model's output is measured against,
and where structure is already declared the declaration *is* the answer
rather than a candidate competing with an extraction (README, "Declared
always wins"). The practical difference is that constraining extraction
improves a graph you are building, and here no graph is being built at all.

The same holds when what a caller declares is a vocabulary rather than a
form. A caller holding documents has no fields to declare, but it may know
which kinds of thing it expects — organizations, people, products — and which
roles it needs kept apart. Declaring those types and typed relations by name
asks the model to use those names where they fit and stamps what matches as
declared; it does not narrow what else the model may propose, and it does not
map a different word onto a declared one, so an undeclared `Company` next to a
declared `Organization` stays visible as what it is. Nor is it the steering §E
keeps out of the prompt: §E is about a sentence the library would put in front
of every call, deciding for every caller what counts as an entity, while a
declaration is one caller's own structure and only that caller's calls carry
it.

A proposal may also say that one type is a kind of another — a *type
relation*, `is-a` — when the caller asks for it or declares a super type. It is
the one claim Eyu makes about types rather than about what the records hold,
and it is held to the same rule as every other: it cites the records that say
so, and a pair no record supports is not proposed. A declared super type is a
floor, as a declared type is: other super types may still be proposed, and a
proposed pair that inverts a declared one is left out. Nothing here aligns a
type to another vocabulary's, and two names for one kind stay two types — the
ends are spelled as the names already in use, which is a rule about spelling,
not about meaning.


Gilles Kassel's *epistemic ontology* position — "we advocate the use of
'epistemic' ontologies, i.e., systems of categories representing our
knowledge of the world, rather than the world directly" ("A plea for
epistemic ontologies", *Applied Ontology* 18(4):367–397, 2023, DOI
10.3233/AO-230031) — names this stance directly and contrasts it with
*realist* upper ontologies such as BFO, which claim to describe "only
entities that exist." Robert B. Allen's "From Ontology to Structured Applied
Epistemology" (arXiv:1610.07241, 2016) frames the same shift as
representations that "make a claim" rather than merely "having" one — the
closest prior formulation to what `IGroundingContract` enforces at the type
level. This is also the footing the methodology layer upstream of Eyu —
[formology](https://github.com/iyulab/formology) — stands on: its own design
rationale reaches for the same epistemic-ontology position for the same
reason, so the lineage inside this stack runs formology → Eyu, one stance
inherited, not two independent arrivals at one paper.

The distinction matters operationally, not just rhetorically: a realist
ontology's job is to be *true*; an epistemic ontology's job is to be
*traceable*. Eyu is built for the second job. `IOntologyProposer`'s output
is never "the entity resolution is X" — it is "the evidence in these sources,
read through this path, supports X with this confidence." (The `path[]` slot
is part of that shape but is caller-supplied: Eyu's own proposer leaves it
empty, so today the traceability that is actually enforced is
claim-to-sources, not claim-to-reasoning-steps — see `IGroundingContract`.)
**Do not read
Eyu's proposals, or any consumer's persisted version of them, as direct
assertions about reality** — they are claims about what the source records
support, and they stop being meaningful the moment they're detached from
their sources.

Writing a proposal in a standard form does not change what it is, and the
export is built so that it cannot. `Eyu.Rdf` writes a proposal as an OWL
ontology — the form a knowledge-graph practice's tools already read — and an
OWL file is ordinarily read as a set of assertions. So nothing is written
bare: every individual carries its claim, the records it cites, its
confidence and whether its type was declared, and every relation carries the
same as an OWL axiom annotation on the assertion itself (a type relation too,
written as `rdfs:subClassOf` and annotated the same way). A consumer that strips those
annotations to get a "clean" graph has turned claims into assertions by
subtraction, which is exactly the detachment the paragraph above warns
against. Two more choices follow from this section rather than from
convenience. Nothing is aligned to an outside vocabulary — innate `Person` is
Eyu's own term, not another vocabulary's `Person` — because that alignment is
the term normalization this library does not perform. And no domain or range
is asserted: that a relation was seen between two types is evidence, while a
range is an axiom, and turning one into the other is a step a caller takes in
their own graph, where it is their claim.

## C. Innate layer vs. acquired layer — decided: exposed as proposal-level provenance 🟡

A judgment engine that starts from nothing has no vocabulary to propose
anything with. `IOntologyProposer` draws on two kinds of vocabulary: an
**innate layer** (a small, domain-independent vocabulary — Person,
Organization, Event, Location, Time, Action, and similar — fixed regardless
of which domain a caller is in) and an **acquired layer** (domain-specific
categories and accumulated pattern knowledge that only exist because a
particular caller's records have been seen before).

The innate layer anchors to **DOLCE** (Borgo, Ferrario, Gangemi, Guarino,
Masolo et al., "DOLCE: A Descriptive Ontology for Linguistic and Cognitive
Engineering", *Applied Ontology* 17(1), 2022; standardised as [ISO/IEC 21838-3:2023](https://www.iso.org/standard/78927.html),
*Top-level ontologies (TLO) — Part 3: DOLCE*), which explicitly frames its
categories as a "cognitive bias" — categories of thought about the world,
not categories of the world — rather than **BFO**. This is worth stating
plainly because it is easy to get backwards: BFO's own designer, Barry
Smith, describes the view that ontology represents "theories or languages
or concepts... not the world itself" as a position "inspired ... by Kant"
that BFO's realism explicitly rejects. Citing BFO as a Kantian-adjacent "a
priori categories" precedent would be citing the wrong side of a debate its
own author staged.

**Decided: the split is exposed, as a proposal-level `VocabularyOrigin`
tag (`Innate` | `Acquired`) on every entity/relation `IOntologyProposer`
returns — not as a sixth port.** The precedent set for entity resolution
(folded into `IOntologyProposer` as part of "core judgment," not split into
a separate port) still applies to *how* this is exposed — no new port, no
`ICommonOntologyPack`/`IDomainOntologyPack` surface. What changed from
"undecided" is narrower: whether the distinction should be visible to a
caller at all, and that is settled by §D, not by taste. §D already commits
Eyu's contract to "routing thresholds should be tuned against observed
precision/recall on held-out cases" — but innate-layer proposals (a small,
near-closed classification problem) and acquired-layer proposals (an
open-ended, sample-size-dependent problem that shifts as a caller's record
history grows) do not share a calibration curve. A caller cannot honor
§D's own requirement without knowing which regime a given confidence value
came from. Leaving the split invisible would make a promise the contract
elsewhere makes impossible to keep — so this is decided by consequence, not
preference: any caller doing confidence-based routing needs it, not just
one caller with a domain-specific reason to want it. Rejected: adding a
seventh/sixth port (`ICommonOntologyPack`-shaped) for this — pure
surface growth with no consumer need distinct from what a one-field tag
already answers.

**Decided next: the tag is stamped, not self-reported, from a closed list.**
The first form of the tag asked the model to report it — the prompt said
only that origin is "Innate" or "Acquired". Measured on a real corpus, a model
answered `Acquired` for every entity, `Person` and `Organization` included: a
model told the two words but not what they mean has nothing to go on, and a
tag it guesses cannot carry the calibration distinction above. So the list
that "and similar" left open is closed, in code, as `InnateVocabulary`:
entity types Person, Organization, Event, Action, Location, Time, and relation
names PartOf, ParticipatesIn, LocatedIn, OccursAt — DOLCE's agentive and
social endurants, perdurants and spatial and temporal regions, and its
primitive relations of parthood, participation and location. After parsing,
the proposer stamps `Innate` on a type or relation name that equals one of
these under lexical comparison (case, separators and Unicode form ignored) and `Acquired`
on anything else; the model is no longer asked. Two things are deliberately
not done. There is no synonym table — a model that writes `Company` used a
domain word, and folding it into `Organization` would be the term
normalization §B rules out; the tag reports the vocabulary actually used.
And the prompt still does not enumerate the list — naming `Person` or
`Organization` there would pull the model's type choices toward them, which
is the steering §E keeps out of the prompt. The list classifies output; it
does not shape it. Revisiting a member of the list is a design decision
recorded here, not a tuning value.

## D. Confidence: routes, but only if calibrated 🟡

The core promise — "confidence routes, it doesn't decide" — is a form of
Kant's distinction between *determining* judgment (subsuming a particular
under an already-given universal) and *reflecting* judgment (searching for
a universal from a particular that doesn't yet have one) (*Critique of the
Power of Judgment*, Introduction IV, 5:179). High-confidence auto-apply
looks like determining judgment: the case is confidently subsumed under an
already-known category. Low-confidence draft-only looks like reflecting
judgment: nothing yet warrants confident subsumption, so a human is asked to
search for the right category instead of trusting the machine's guess.

This framing is offered as a heuristic, not a load-bearing claim — treat it
as an explanation of *why* three routing tiers make sense, not as evidence
that they're correctly calibrated.

**This is the one place in this document where the caveat is not optional.**
Self-reported model confidence is not trustworthy on its own. A published
case of fine-tuned local-model confidence collapsing to a near-constant
value (reported around 0.95, with an ECE near 0.174 and AUC-ROC near 0.500 —
i.e. no discriminative power at all) shows self-reported confidence can be
useless as a routing signal even while looking plausible. **Any
`IModelClient` implementation's confidence output must be treated as
uncalibrated unless that implementation states otherwise**, and routing
thresholds should be tuned against observed precision/recall on held-out
cases — never against the raw self-reported number alone. External
calibration (Platt scaling, temperature scaling, or an equivalent) is a
consumer- or `IModelClient`-implementation concern; Eyu's contract does not
mandate one specific technique, but it does mandate that raw confidence
never be trusted uncalibrated. The opposite case exists too: with one model on one
public task the stated number did sort right proposals from wrong ones
([status](status.md#whether-a-stated-confidence-says-anything)). That is why the
rule is to count on your own cases, not to discard the number.

The three tiers are exposed as code rather than as prose the caller must
re-implement: `RoutingPolicy` (one `RoutingThresholds` pair per
`VocabularyOrigin`, because §C says the two regimes do not share a
calibration curve) turns a confidence into a `ProposalRoute`, and `Trace`
carries the result in HoneAI's `ITracedPrediction<T>` /
`PredictionProvenance` — an existing, zero-dependency provenance contract
from the same organisation, reused instead of reinvented. No default
thresholds ship, for the reason this section gives: a default would be a
calibration claim Eyu cannot make. The gate itself (`IHitlGate`) stays on
the consumer side — Eyu proposes, it never applies.

## E. Does Eyu become the thing the methodology argues against? 🟢

The methodology this stack is built on argues against requiring an ontology
designer as a precondition for using the system — against forcing every
project's structure through a translator who must first master ontology
vocabulary. It's fair to ask whether Eyu's innate layer (§C) reintroduces
exactly that: doesn't *someone* still have to design the categories?

The answer is no, and the reason is scope, not effort: the innate layer is a
fixed, minimal, domain-independent grammar — decided once,
shared across every domain, never touched by a project team. It answers
"what kind of thing counts as an entity or event at all," not "what does
*this* domain's data mean." Domain-specific structure — the part that
actually requires someone to know the domain — only ever grows from
accumulated records that have already passed through the structural gate
(§A) upstream. Nobody sits down to design an ontology before using the
system; the acquired layer is a consequence of use, not a precondition for
it. The innate layer is closer to a fixed piece of infrastructure (like
agreeing what a timestamp format is) than to the kind of ontology authorship
the methodology is arguing against.

One consequence of that scope is already visible in the code, and is kept
there on purpose: `SinglePassOntologyProposer`'s prompt does not say what
counts as an entity, nor which kinds named in the records should become
types rather than instances of a more general type. A model given a record
that names a *kind* of cause may stand that kind up as its own type or fold
it into an instance of `Cause`; the competency-question harness reports
which it did, and a question that can only be answered by the former stays
unreached when the model chose the latter. That is a measurement of the
model's modelling choice, not a defect in the prompt — and a prompt sentence
steering the choice would be an innate-grammar decision made in the wrong
place, one that also turns the harness from an instrument into a target.
Closing the innate vocabulary (§C) did not change this: that list classifies
what the model proposed, after the fact, and is never shown to it. The
preamble stays silent, and a test pins it so that silence cannot end by
accident. The type-relations channel keeps the silence: a call that asks for
type relations is told what one is and that the records must support it, and
nothing about which kinds should be types — so a kind the model folded into an
instance is still a kind no type relation can name, and the measurement still
sees the model's choice.

## What this document deliberately does not claim 🔴

Recorded here so a future revision doesn't reintroduce them without
re-litigating why they were set aside:

- **Entity resolution is not framed as any philosophical analogy** (e.g. to
  the unity of apperception). It is folded into `IOntologyProposer` as
  ordinary engineering judgment — proposing what an entity *is* already
  implies deciding which records denote the same one. No stronger claim is
  made or needed.
- **Free-text-to-structured extraction is not "creative" in any strong
  sense.** Where a caller's declared structure already fixes what fields
  exist, filling them from unstructured text is closer to applying an
  already-given category to a particular case than to originating a new one
  — the interesting design act, if there is one, is choosing what fields the
  structure has in the first place, and that choice is made upstream of Eyu
  (by whoever declares the structure), not inside it.
- **The characterizations of other systems in §B are not competitive claims,
  and are not maintained as though they were.** They exist only to stop a
  reader importing a different promise into these words, and they describe
  those systems as of 2026-09. Nothing gates them — they are not this
  project's code — so if one of them changes, the correction is to fix the
  sentence or drop it, never to defend it. A stale characterization of
  someone else's design is worse than none.
