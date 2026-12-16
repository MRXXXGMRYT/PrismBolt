# LOG12 — Collapsing a tab group loses the active tab; expanding does not restore it

Status: **Open** (original report, archived after the fix; see `docs/LOG12.md`)
Severity: **Major** (M2) — collapsing a group with the active tab hid the page and left home; expanding did not reactivate it; the replacement could be in another collapsed group.
Area: Spaces / tab groups — `src/PrismBolt.App/ViewModels/MainViewModel.Spaces.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Default space; group "Research" containing an `example.com` tab.

## Reproduction

1. Put a tab in a group.
2. With that tab active, collapse the group.
3. Expand the group.

## Expected

- Collapse hides members and activates a visible replacement outside collapsed groups.
- Expand restores the previously active member automatically.

## Actual

- After collapse, no tab was active (home shown).
- After expand, the member was visible but inactive; home content stayed until clicked.
- Replacement selection could pick a tab inside another collapsed group.

## Suspected cause

- The collapsed member was not remembered; replacement filtered only the current group.

## Proposed fix (needs approval)

- Remember the active member per collapsed group; pick replacements outside all collapsed groups; restore the member on expand when no active tab exists; clear the memory on group delete/space reload.

## Evidence

- Observed during group runtime verification.
