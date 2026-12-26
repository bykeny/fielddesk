import type { ToolCall } from '../api/client';

/** The API's own words for each refusal are written for the model. These are for people. */
const explanations: [pattern: RegExp, text: string][] = [
  [/Call GetDeviceStatus and read/, 'It had not checked the tracker yet.'],
  [/A reset needs all of/, 'The tracker did not meet the rules for a reset.'],
  [/also calls ResetDevice/, 'It asked for a reset at the same time, and a person must decide on that first.'],
  [/an earlier call in the same response/, 'It had already finished with another step.'],
  [/^Not in any search result/, 'It named a manual section that it had not read.'],
  [/no longer exists/, 'It named a manual section that no longer exists.'],
  [/must be (one of|a text|a list)/, 'Something was missing or not allowed in this step.'],
];

/** Says in plain words why a step was refused. An unknown reason still gets a true sentence. */
export function explainRefusal(call: ToolCall, hasDevice: boolean): string {
  const error = call.error ?? '';
  if (error.includes('is not available for this ticket')) {
    switch (call.name) {
      case 'GetDeviceStatus': return 'No tracker is linked to this ticket.';
      case 'ResetDevice': return hasDevice ? 'A person had already decided on a reset.' : 'No tracker is linked to this ticket.';
      case 'SearchManuals':
      case 'SubmitDraft': return 'It is not known which tracker model this ticket is about.';
      default: return 'This step does not exist.';
    }
  }

  return explanations.find(([pattern]) => pattern.test(error))?.[1] ?? 'The system did not accept this step.';
}
