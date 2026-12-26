import { useId, type ReactNode } from 'react';
import styles from './TextField.module.css';

/** The API's limit for a message to the customer. */
export const TEXT_LENGTH = 10_000;

/** What is wrong with a text, in the same limits as the API. Null if it can be sent. */
export function findProblem(text: string, maxLength: number): string | null {
  if (text.trim() === '') {
    return 'Write a text first.';
  }

  return text.length > maxLength ? `The text is ${text.length - maxLength} characters too long.` : null;
}

interface Props {
  label: string;
  value: string;
  onChange: (value: string) => void;
  maxLength: number;
  disabled: boolean;
  hint?: ReactNode;
  autoFocus?: boolean;
}

export function TextField({ label, value, onChange, maxLength, disabled, hint, autoFocus }: Props) {
  const id = useId();
  const isTooLong = value.length > maxLength;
  return (
    <div className={styles.field}>
      <label htmlFor={id}>{label}</label>
      <textarea
        id={id}
        value={value}
        onChange={event => onChange(event.target.value)}
        disabled={disabled}
        autoFocus={autoFocus}
        aria-invalid={isTooLong}
        aria-describedby={`${id}-hint`}
      />
      <div id={`${id}-hint`} className="note">
        {isTooLong && <p><strong>{findProblem(value, maxLength)}</strong></p>}
        {hint}
      </div>
    </div>
  );
}
