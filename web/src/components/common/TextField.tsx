import type { ComponentProps } from 'react';

type TextFieldProps = {
  id: string;
  label: string;
  onValue: (value: string) => void;
} & Omit<ComponentProps<'input'>, 'id' | 'onChange'>;

export function TextField({ id, label, onValue, ...input }: TextFieldProps) {
  return (
    <div>
      <label htmlFor={id} className="block text-sm font-semibold text-soft">
        {label}
      </label>
      <input id={id} required onChange={(e) => onValue(e.target.value)} className="field" {...input} />
    </div>
  );
}
