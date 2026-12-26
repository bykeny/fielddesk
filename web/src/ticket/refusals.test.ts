import { expect, it } from 'vitest';
import { explainRefusal } from './refusals';

// The texts come from AgentTools.cs and ResetRules.cs.
it.each([
  ['ResetDevice', 'Refused. Call GetDeviceStatus and read its result first.', 'It had not checked the tracker yet.'],
  ['ResetDevice', 'Refused. A reset needs all of: last error E-512, main power.', 'The tracker did not meet the rules for a reset.'],
  ['SubmitDraft', 'Refused, because the same response also calls ResetDevice.', 'It asked for a reset at the same time, and a person must decide on that first.'],
  ['SearchManuals', 'Refused, because an earlier call in the same response was accepted.', 'It had already finished with another step.'],
  ['SubmitDraft', 'Not in any search result you have read: a#b. Use source_key values from the results.', 'It named a manual section that it had not read.'],
  ['SubmitDraft', "The section 'a#b' no longer exists. Search again.", 'It named a manual section that no longer exists.'],
  ['Escalate', "'urgency' must be one of: low, normal, high.", 'Something was missing or not allowed in this step.'],
  ['ResetDevice', "The tool 'ResetDevice' is not available for this ticket.", 'A person had already decided on a reset.'],
  ['OrderPizza', "The tool 'OrderPizza' is not available for this ticket.", 'This step does not exist.'],
  ['SubmitDraft', 'Something new.', 'The system did not accept this step.'],
])('explains %s: %s', (name, error, text) => {
  const explanation = explainRefusal({ name, arguments: null, error }, true);
  expect(explanation).toBe(text);
  expect(explanation).not.toMatch(/[A-Z][a-z]+[A-Z]|_/);
});
