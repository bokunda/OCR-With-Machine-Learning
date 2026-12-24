import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { apiClient, ApiError } from '../../../api/client';
import type { DocumentDetailDto } from '../../../types/api';
import { UploadModal } from '../UploadModal';
import * as photoTools from '../../../capture/photo';

describe('UploadModal', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('uploads files one by one, reports failures, and keeps only failed files for retry', async () => {
    const upload = vi
      .spyOn(apiClient, 'uploadDocuments')
      .mockImplementation(async (_folder, _hint, [file]) => {
        if (file.name === 'bad.pdf') throw new ApiError("'bad.pdf' could not be read.", 400);
        return [{ id: file.name } as DocumentDetailDto];
      });
    const onUploaded = vi.fn();
    const onClose = vi.fn();
    const { container } = render(
      <UploadModal open folderId="f1" folderName="F" onClose={onClose} onUploaded={onUploaded} />,
    );

    fireEvent.change(container.querySelector('input[type="file"]')!, {
      target: { files: [new File(['x'], 'bad.pdf'), new File(['x'], 'good.png')] },
    });
    fireEvent.click(screen.getByRole('button', { name: /upload 2 files/i }));

    await waitFor(() => expect(onUploaded).toHaveBeenCalledWith([{ id: 'good.png' }], true));
    expect(upload).toHaveBeenCalledTimes(2);
    expect(onClose).not.toHaveBeenCalled();
    expect(await screen.findByText("'bad.pdf' could not be read.")).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /upload 1 file$/i })).toBeInTheDocument();
  });

  it('takes a photo, straightens it and adds it to the files', async () => {
    URL.createObjectURL = vi.fn(() => 'blob:preview');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(photoTools, 'loadPhoto').mockResolvedValue(document.createElement('canvas'));
    vi.spyOn(photoTools, 'toPreview').mockResolvedValue(new Blob());
    vi.spyOn(photoTools, 'straighten').mockResolvedValue(new Blob(['page']));
    vi.spyOn(apiClient, 'findPageCorners').mockResolvedValue(null);
    const upload = vi.spyOn(apiClient, 'uploadDocuments').mockResolvedValue([]);
    render(<UploadModal open folderId="f1" folderName="F" onClose={vi.fn()} onUploaded={vi.fn()} />);

    fireEvent.change(screen.getByTestId('camera-input'), { target: { files: [new File(['x'], 'IMG_1.HEIC')] } });
    const crop = await screen.findByRole('button', { name: 'Crop and straighten' });
    await waitFor(() => expect(crop).toBeEnabled());
    fireEvent.click(crop);
    fireEvent.click(await screen.findByRole('button', { name: /upload 1 file$/i }));
    await waitFor(() => expect(upload).toHaveBeenCalled());
    expect(upload.mock.lastCall?.[2][0].name).toMatch(/^Photo \d{4}-\d{2}-\d{2} \d{2}\.\d{2}\.\d{2}\.jpg$/);
  });

  it('says where a file already is, and uploads it again only when asked', async () => {
    const upload = vi
      .spyOn(apiClient, 'uploadDocuments')
      .mockImplementation(async (_folder, _hint, [file], allowDuplicate) => {
        if (file.name === 'scan.png' && !allowDuplicate) {
          throw new ApiError('Already there.', 409, undefined, {
            documentId: 'd1',
            fileName: 'original.png',
            folderId: 'f0',
            folderName: 'Contracts',
          });
        }
        if (file.name === 'bad.pdf') throw new ApiError("'bad.pdf' could not be read.", 400);
        return [{ id: file.name } as DocumentDetailDto];
      });
    const onClose = vi.fn();
    const { container } = render(
      <MemoryRouter>
        <UploadModal open folderId="f1" folderName="F" onClose={onClose} onUploaded={vi.fn()} />
      </MemoryRouter>,
    );

    fireEvent.change(container.querySelector('input[type="file"]')!, {
      target: { files: [new File(['x'], 'scan.png'), new File(['x'], 'bad.pdf')] },
    });
    fireEvent.click(screen.getByRole('button', { name: /upload 2 files/i }));

    expect(await screen.findByText(/scan\.png, in Contracts as original\.png/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open it' })).toHaveAttribute('href', '/documents/d1');

    fireEvent.click(screen.getByRole('button', { name: 'Upload it anyway' }));
    await waitFor(() => expect(upload).toHaveBeenCalledTimes(3));
    expect(upload.mock.lastCall?.[3]).toBe(true);
    await waitFor(() => expect(screen.queryByText(/original\.png/)).not.toBeInTheDocument());

    // The file that failed is still there to retry.
    expect(screen.getByRole('button', { name: /upload 1 file$/i })).toBeInTheDocument();
    expect(onClose).not.toHaveBeenCalled();
  });
});
