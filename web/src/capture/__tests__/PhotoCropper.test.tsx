import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../api/client';
import type { Corners } from '../perspective';
import { PhotoCropper } from '../PhotoCropper';
import * as photoTools from '../photo';

const photo = document.createElement('canvas');
const found: Corners = [
  { x: 0.2, y: 0.2 },
  { x: 0.8, y: 0.2 },
  { x: 0.8, y: 0.8 },
  { x: 0.2, y: 0.8 },
];

describe('PhotoCropper', () => {
  beforeEach(() => {
    URL.createObjectURL = vi.fn(() => 'blob:preview');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(photoTools, 'toPreview').mockResolvedValue(new Blob());
  });
  afterEach(() => vi.restoreAllMocks());

  it('starts from the suggested corners and moves them with the keyboard', async () => {
    vi.spyOn(apiClient, 'findPageCorners').mockResolvedValue(found);
    const page = new Blob(['page']);
    const straighten = vi.spyOn(photoTools, 'straighten').mockResolvedValue(page);
    const onDone = vi.fn();
    render(<PhotoCropper photo={photo} onDone={onDone} onCancel={vi.fn()} />);

    const corner = await screen.findByRole('button', { name: 'Top left corner' });
    await waitFor(() => expect(corner).toHaveStyle({ left: '20%' }));
    fireEvent.keyDown(corner, { key: 'ArrowLeft', shiftKey: true });
    fireEvent.click(screen.getByRole('button', { name: 'Crop and straighten' }));
    await waitFor(() => expect(onDone).toHaveBeenCalledWith(page));
    expect(straighten.mock.lastCall?.[1][0].x).toBeCloseTo(0.15);
    expect(straighten.mock.lastCall?.[1][0].y).toBeCloseTo(0.2);
  });

  it('works without a suggestion, refuses crossed corners, and can keep the whole photo', async () => {
    vi.spyOn(apiClient, 'findPageCorners').mockRejectedValue(new Error('offline'));
    const whole = new Blob(['whole']);
    vi.spyOn(photoTools, 'toJpeg').mockResolvedValue(whole);
    const onDone = vi.fn();
    render(<PhotoCropper photo={photo} onDone={onDone} onCancel={vi.fn()} />);

    const corner = await screen.findByRole('button', { name: 'Top left corner' });
    const crop = screen.getByRole('button', { name: 'Crop and straighten' });
    expect(crop).toBeEnabled();
    for (let i = 0; i < 19; i++) fireEvent.keyDown(corner, { key: 'ArrowRight', shiftKey: true });
    expect(crop).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Use the whole photo' }));
    await waitFor(() => expect(onDone).toHaveBeenCalledWith(whole));
  });
});
