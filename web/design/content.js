// Shared content of both prototypes. ?case=two shows the layout test with two cited sections.
const t = (key, text) => `<mark data-t="${key}">${text}</mark>`;
const missing = text => `<span class="missing">${text}</span>`;

const roaming = {
  id: 'roaming',
  heading: `Firmware 3.1.x roaming fault (${t('e212', 'E-212')})`,
  name: 'Firmware 3.1.x roaming fault',
  body: `<p>Versions ${t('v310', '3.1.0')} to ${t('v314', '3.1.4')} can stay offline with ${t('e212', 'E-212')} after crossing a border by road or ferry. The SIM is not faulty, so do not replace it.</p>
    <ol><li>Restart the tracker. This normally restores the connection for several hours.</li>
    <li>While it is online, update to firmware ${t('v320', '3.2.0')}.</li></ol>`,
};
const restart = {
  id: 'restart',
  heading: 'Restart and remote reset',
  name: 'Restart and remote reset',
  body: `<p>Customers often say "reset" when they mean "restart". These are different actions.</p>
    <ul><li><strong>Restart:</strong> safe, and keeps all stored records. Remove the ${t('a3', '3 A')} fuse, hold the side button for ${t('s10', '10 seconds')} until all LEDs turn off, wait ${t('s30', '30 seconds')}, then refit the fuse. Removing the fuse alone is not enough, because the backup battery keeps the tracker running.</li>
    <li><strong>Remote reset:</strong> sent by support. It restores factory settings and <strong>permanently deletes all unsent records</strong>. It needs human approval and is only allowed under the rules in E-512.</li></ul>`,
};

const cases = {
  // The draft that the agent really wrote for this ticket.
  one: {
    sections: [roaming],
    draft: `<p>Do not swap the SIM. Your tracker is running firmware version ${t('v314', '3.1.4')}, which has a known roaming fault (${t('e212', 'E-212')}) after crossing a border by ferry. The SIM is not faulty.</p>
      <ol><li>Restart the tracker.</li><li>While it is online, update to firmware ${t('v320', '3.2.0')}.</li></ol>`,
    terms: [
      { key: 'v314', text: '3.1.4', found: ['roaming', 'device'] },
      { key: 'e212', text: 'E-212', found: ['roaming'] },
      { key: 'v320', text: '3.2.0', found: ['roaming'] },
    ],
    missing: [],
  },
  // Written by hand to test the layout. "15 minutes" is true, but it is in a section that is not cited.
  two: {
    sections: [roaming, restart],
    draft: `<p>Do not swap the SIM. ${t('truck2', 'Truck 2')} runs firmware ${t('v314', '3.1.4')}. Versions ${t('v310', '3.1.0')} to ${t('v314', '3.1.4')} can stay offline with ${t('e212', 'E-212')} after a ferry crossing. The SIM is not faulty.</p>
      <ol><li>Restart the tracker: remove the ${t('a3', '3 A')} fuse, hold the side button for ${t('s10', '10 seconds')} until all LEDs turn off, wait ${t('s30', '30 seconds')}, then refit the fuse.</li>
      <li>While it is online, update to firmware ${t('v320', '3.2.0')}. This takes about ${missing('15 minutes')}.</li></ol>`,
    terms: [
      { key: 'truck2', text: 'Truck 2', found: ['ticket'] },
      { key: 'v314', text: '3.1.4', found: ['roaming', 'device'] },
      { key: 'v310', text: '3.1.0', found: ['roaming'] },
      { key: 'e212', text: 'E-212', found: ['roaming'] },
      { key: 'a3', text: '3 A', found: ['restart'] },
      { key: 's10', text: '10 seconds', found: ['restart'] },
      { key: 's30', text: '30 seconds', found: ['restart'] },
      { key: 'v320', text: '3.2.0', found: ['roaming'] },
    ],
    missing: ['15 minutes'],
  },
};

const caseName = new URLSearchParams(location.search).get('case') === 'two' ? 'two' : 'one';
const current = cases[caseName];
const placeNames = {
  ticket: 'Customer\'s message',
  device: 'Tracker, firmware',
  ...Object.fromEntries(current.sections.map(s => [s.id, s.name])),
};

document.querySelector('#draft-text').innerHTML = current.draft;
document.querySelector('#sections').innerHTML = current.sections
  .map(s => `<section data-place="${s.id}"><h3>${s.heading}</h3>${s.body}</section>`).join('');
document.querySelector('#missing').innerHTML = current.missing.length
  ? `Not found in the sources: <span class="missing">${current.missing.join(', ')}</span>` : '';
// Mark only what the draft also says.
const keys = new Set(current.terms.map(term => term.key));
for (const el of document.querySelectorAll('mark[data-t]')) if (!keys.has(el.dataset.t)) el.replaceWith(...el.childNodes);

document.querySelector('#prototype-note').innerHTML = caseName === 'one'
  ? 'Prototype, buttons do nothing. This is the draft that the agent really wrote. <a href="?case=two">Show the test with two cited sections</a>'
  : 'Prototype, buttons do nothing. This draft was written by hand to test the layout. <a href="?case=one">Show the real draft</a>';

// Pointing at a term, or moving to it with the keyboard, picks it out everywhere.
function select(key) {
  document.body.classList.toggle('has-selection', Boolean(key));
  for (const el of document.querySelectorAll('[data-t]')) el.classList.toggle('on', el.dataset.t === key);
}
for (const [on, off] of [['mouseover', 'mouseout'], ['focusin', 'focusout']]) {
  document.addEventListener(on, e => { const el = e.target.closest('[data-t]'); if (el) select(el.dataset.t); });
  document.addEventListener(off, e => { if (e.target.closest('[data-t]')) select(null); });
}
