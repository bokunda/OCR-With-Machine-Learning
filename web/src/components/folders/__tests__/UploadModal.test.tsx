import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { apiClient, ApiError } from '../../../api/client';
import type { DocumentDetailDto } from '../../../types/api';
import { UploadModal } from '../UploadModal';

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
    fireEvent.click(screen.getByRole('button', { name: /run pipeline \(2\)/i }));

    await waitFor(() => expect(onUploaded).toHaveBeenCalledWith([{ id: 'good.png' }], true));
    expect(upload).toHaveBeenCalledTimes(2);
    expect(onClose).not.toHaveBeenCalled();
    expect(await screen.findByText("'bad.pdf' could not be read.")).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /run pipeline \(1\)/i })).toBeInTheDocument();
  });
});
