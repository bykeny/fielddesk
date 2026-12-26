# Design: the wiring loom

FieldDesk is a work tool for a support agent who answers for what the AI sends. The one question on the screen is: does
this draft agree with its evidence? So the draft sits between the problem and the manual, and a drawn wire joins each
code, version and number in the draft to the places where the same text was found. That is the one bold element.
Everything around it is quiet.

## Colours

| Name | Value | Use |
|---|---|---|
| Enamel | `#F3F6F5` | Page background |
| Ink | `#1C2B2D` | Text, strong lines, the wires of every second cited section |
| Wire blue | `#1F5F8B` | Wires, links, focus |
| Ground grey | `#5C6B6C` | Labels and secondary text |
| Ignition yellow | `#E0A800` | **A person must act.** Only the status mark and the main button |
| Red | `#B3261E` | **Data is deleted.** Only the reset button and the number of records that it deletes |

- White is for the sheet with the draft or the decision. `#C3CDCC` is for thin lines.
- Yellow is never used for anything else. Red is not used for errors. An error says what happened and what to do.
- The reset button is red, not yellow, although a person must act.
- Colour is never the only sign. The status is always written out, and a crossing wire has a gap.

## Type

Barlow, hosted locally, in 400, 500 and 600. It is based on Californian road signs and number plates, so it belongs to
vehicles, and it stays readable in narrow columns. Sizes: 26 page title, 18 section title, 17 draft, 16 text, 15 tables,
14 notes. Sentence case, no monospace, no capitals for labels.

- A value and its unit stay on one line, such as "2 days 13 h" or "25.4 V".
- Facts are separated by space or a table line, never by dots or arrows.

## Layout

- From 1181 px: problem, draft and manual are three columns, with room for the wires between them. The page scrolls as
  a whole. A column that scrolls on its own would pull the wires away from their text.
- Below that there is one column, in this order: message, draft with its connection list, manual sections, tracker
  values, what the agent did. The list replaces the wires and names both ends.
- The button bar stays at the bottom of the window but belongs to the page. At the end of the page it lies below the
  content and hides nothing. There is always space above it.
- Lines separate things. Boxes are only for the sheet, so there are no cards and no shadows.

## Wires

- A wire means "the same text is in both places". It does not prove that the reply is right, and the screen says so.
- Places: the cited sections on the right, the customer's message and the tracker's values on the left.
- With up to 2 cited sections and 8 wires on each side of the draft, all wires are visible. The limit is per side,
  because that is where wires get in each other's way. Selecting a term greys out the others.
- Above either limit, only the wires of the selected term are visible. A term is selected by pointer, tap or keyboard.
- The labels at the draft and the underlined terms are always visible.
- Wires that end on the same line don't cross. Where a crossing can't be avoided, the wire below has a gap.
- A term without a place gets a dotted line and is listed as "Not found in the sources". This is neutral, not an error:
  "six hours" and "6 hours" mean the same.

## Tickets without wires

The columns stay the same, so nothing jumps when the status changes. Left is the problem, the sheet in the middle says
what is going on, and on the right are the agent's steps. No column is empty.

| State | Sheet | Right column |
|---|---|---|
| New | What the agent will do, and that nothing is sent without a person. The error of a failed run | What happens next |
| Processing | That the agent is working, and since when | The steps so far |
| Question without sources | The question, and why it has no sources | What the agent did |
| AwaitingApproval | What the reset deletes, why the agent asks for it, when the request expires, and each rule with the tracker's value | What the agent did |
| Escalated | Why a person must take over, and the field for the reply. A rejected draft or a decided reset | What the agent did |

## Decisions

- The bar holds the buttons and one short note: what follows, or what is still missing. A ticket that needs nobody has no bar.
- The main button is yellow. The reset button is red and grey until the consent is ticked. The consent is for one number
  of records, so it is empty again when that number changes, and after an approval that did not work.
- Rules for a reset are sentences, such as "The tracker is active", with "Met" or "Not met" and the tracker's value. The
  consent is last, as "You confirm this".
- If a rule is not met, there is no number to delete, no consent and no reset button. The sheet says why.
- After an approval without an answer, the screen checks for about 15 seconds before it says that it did not arrive.
- While a draft is edited, its field takes the place of the sheet and the wires are hidden. They belong to the AI's text.
- The result appears below the title, takes the focus and is read aloud. It describes the ticket as it was loaded after
  the decision, never what was expected. As long as it could not be loaded, no further decision is possible.
- A typed text is never lost. If its field is gone, because somebody else decided first, it stays below the result.
- A refused step is explained in plain words. The original text is behind "Technical reason".

## Inbox

A plain table with lines, not cards. A ticket that waits for a person has the yellow mark and a bold subject. On a
phone each row becomes a short block between two lines. The first filter is "Needs you": draft ready, reset to decide
and handed over.

## Wording

Plain verbs. A button says what happens, and the result uses the same word: "Send reply", then "Reply sent".
