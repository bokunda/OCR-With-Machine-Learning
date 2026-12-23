import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { apiClient, ApiError } from '../../api/client';
import { AuthProvider } from '../../context/AuthContext';
import type { ReviewLineDto } from '../../types/api';
import { ReviewPage } from '../ReviewPage';

const line = (id: string, text: string): ReviewLineDto => ({
  lineId: id,
  documentId: 'doc',
  documentName: 'scan.png',
  folderName: 'F',
  pageNumber: 1,
  lineIndex: 0,
  pageWidth: 1000,
  pageHeight: 500,
  imageUrl: '/image',
  text,
  confidence: 0.5,
  box: { x1: 0.1, y1: 0.2, x2: 0.5, y2: 0.24 },
});

const renderPage = () =>
  render(
    <AuthProvider>
      <MemoryRouter>
        <ReviewPage />
      </MemoryRouter>
    </AuthProvider>,
  );

const input = () => screen.getByLabelText<HTMLInputElement>('Text of the line');

describe('ReviewPage', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('confirms with Enter, skips and goes back with arrows, and returns to skipped lines', async () => {
    vi.spyOn(apiClient, 'getReviewQueue')
      .mockResolvedValueOnce({ total: 3, lines: [line('a', 'A'), line('b', 'B'), line('c', 'C')] })
      .mockResolvedValue({ total: 0, lines: [] });
    const check = vi.spyOn(apiClient, 'checkLine').mockResolvedValue();
    renderPage();

    await screen.findByText('3 lines to check');
    const viewBox = screen.getByRole('img').getAttribute('viewBox')!.split(' ').map(Number);
    expect(viewBox.map(Math.round)).toEqual([70, 70, 460, 80]);

    fireEvent.keyDown(input(), { key: 'ArrowDown' });
    expect(input().value).toBe('B');
    fireEvent.keyDown(input(), { key: 'ArrowUp' });
    expect(input().value).toBe('A');
    fireEvent.keyDown(input(), { key: 'ArrowDown' });

    fireEvent.change(input(), { target: { value: 'B fixed' } });
    fireEvent.submit(input().form!);
    await screen.findByText('2 lines to check');
    expect(check).toHaveBeenLastCalledWith('b', 'B fixed');
    expect(input().value).toBe('C');

    fireEvent.submit(input().form!);
    await screen.findByText('1 line to check');
    expect(input().value).toBe('A');

    fireEvent.submit(input().form!);
    await screen.findByText('Nothing to check');
  });

  it('keeps the correction when saving fails, and moves past a line that is gone', async () => {
    vi.spyOn(apiClient, 'getReviewQueue').mockResolvedValue({
      total: 2,
      lines: [line('a', 'A'), line('b', 'B')],
    });
    vi.spyOn(apiClient, 'checkLine')
      .mockRejectedValueOnce(new ApiError('Locked by someone.', 409))
      .mockRejectedValueOnce(new ApiError('Gone.', 404));
    renderPage();

    await screen.findByText('2 lines to check');
    fireEvent.change(input(), { target: { value: 'mine' } });
    fireEvent.submit(input().form!);
    await screen.findByText('Locked by someone.');
    expect(input().value).toBe('mine');

    fireEvent.submit(input().form!);
    await waitFor(() => expect(input().value).toBe('B'));
  });
});
