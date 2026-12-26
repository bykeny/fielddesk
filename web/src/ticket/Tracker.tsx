import type { Device } from '../api/client';
import { capitalize, formatDateTime, formatDuration, formatRecords } from '../format';
import { MarkedText } from './TermContext';
import styles from './Tracker.module.css';

const NOT_REPORTED = 'Not reported';

/** The values as they are shown, which is also the text that the draft is compared with. */
export function deviceValues(device: Device): [name: string, value: string][] {
  const { mode, ignition, powerSource, supplyVoltage, network, unsentRecords, failedSyncs } = device.status;
  const power = [
    powerSource && capitalize(powerSource),
    supplyVoltage !== null && `${supplyVoltage}\u00a0V`,
  ].filter(Boolean).join(', ');
  return [
    ['Model', device.model],
    ['Firmware', device.firmwareVersion],
    ['Mode', mode ? capitalize(mode) : NOT_REPORTED],
    ['Network', network ? capitalize(network) : NOT_REPORTED],
    ['Ignition', ignition ? capitalize(ignition) : NOT_REPORTED],
    ['Power', power || NOT_REPORTED],
    ['Backup battery', device.batteryPercent === null ? NOT_REPORTED : `${device.batteryPercent}%`],
    ['Last error', device.lastErrorCode ?? 'None'],
    ['Unsent', unsentRecords === null ? NOT_REPORTED : formatRecords(unsentRecords)],
    ['Failed syncs', failedSyncs === null ? NOT_REPORTED : String(failedSyncs)],
  ];
}

export function Tracker({ device }: { device: Device | null }) {
  if (!device) {
    return (
      <section>
        <h2>Tracker</h2>
        <p>No tracker is linked to this ticket.</p>
      </section>
    );
  }

  const isOffline = device.status.mode === 'offline';
  return (
    <section data-place="device">
      <h2>
        <MarkedText>{device.label}</MarkedText>, tracker <span className="nowrap">{device.serial}</span>
      </h2>
      <dl className={styles.values}>
        <dt>Last report</dt>
        <dd>{device.lastSeenAt ? <LastReport at={device.lastSeenAt} asOf={device.asOf} /> : 'Never'}</dd>
        {deviceValues(device).map(([name, value]) => (
          <div key={name} className={styles.row}>
            <dt>{name}</dt>
            <dd><MarkedText>{value}</MarkedText></dd>
          </div>
        ))}
      </dl>
      <p className="note">
        {isOffline
          ? 'The tracker is offline. These are the last values it sent.'
          : <>Values checked {formatDateTime(device.asOf)}.</>}
      </p>
    </section>
  );
}

/** Compared with the time of the check and not with now, because the sample devices have a fixed time. */
function LastReport({ at, asOf }: { at: string; asOf: string }) {
  return (
    <>
      {formatDateTime(at)}, <span className="nowrap">{formatDuration(Date.parse(asOf) - Date.parse(at))}</span> before
      this check
    </>
  );
}
