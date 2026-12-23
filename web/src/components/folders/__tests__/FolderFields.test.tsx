import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../../api/client';
import type { FolderDto } from '../../../types/api';
import { FolderFields } from '../FolderFields';

const folder: FolderDto = {
  id: 'f1',
  name: 'Contracts',
  slug: 'contracts',
  documentCount: 0,
  createdByUsername: 'ana',
  createdAtUtc: '2026-01-01T00:00:00Z',
  isOwner: true,
  members: [],
  customFields: [{ id: 'c1', name: 'Contract number', labels: ['Broj ugovora', 'Ugovor br'], type: 'Text' }],
};

describe('FolderFields', () => {
  afterEach(() => vi.restoreAllMocks());

  it('edits a field with its labels', async () => {
    const save = vi.spyOn(apiClient, 'saveCustomField').mockResolvedValue(folder.customFields[0]);
    const onChanged = vi.fn();
    render(<FolderFields folder={folder} onChanged={onChanged} />);
    fireEvent.click(screen.getByRole('button', { expanded: false }));
    fireEvent.click(screen.getByRole('button', { name: 'Edit Contract number' }));
    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'Number' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(onChanged).toHaveBeenCalled());
    expect(save).toHaveBeenCalledWith('f1', 'c1', {
      name: 'Contract number',
      labels: ['Broj ugovora', ' Ugovor br'],
      type: 'Number',
    });
  });

  it('shows members the fields without a way to change them', () => {
    const { rerender } = render(<FolderFields folder={{ ...folder, isOwner: false }} onChanged={vi.fn()} />);
    fireEvent.click(screen.getByRole('button', { expanded: false }));
    expect(screen.getByText('Contract number')).toBeInTheDocument();
    expect(screen.getAllByRole('button')).toHaveLength(1);
    rerender(<FolderFields folder={{ ...folder, isOwner: false, customFields: [] }} onChanged={vi.fn()} />);
    expect(screen.queryByRole('button')).toBeNull();
  });
});
