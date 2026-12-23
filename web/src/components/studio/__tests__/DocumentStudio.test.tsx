import { useState } from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { InteractivePageCanvas } from '../InteractivePageCanvas';
import { OcrLinesEditor } from '../OcrLinesEditor';
import { ExtractedFieldsPanel } from '../ExtractedFieldsPanel';
import { CodesPanel } from '../CodesPanel';
import { TablesPanel } from '../TablesPanel';
import { ClassificationCard } from '../ClassificationCard';
import type { DocumentPageDto, OcrLineItemDto } from '../../../types/api';

const sampleLines: OcrLineItemDto[] = [
  {
    id: 'line-1',
    pageNumber: 1,
    lineIndex: 0,
    text: 'DRIVER LICENSE',
    originalText: 'DRIVER L1CENSE',
    isReviewed: true,
    confidence: 0.94,
    x1: 0.1,
    y1: 0.08,
    x2: 0.55,
    y2: 0.14,
  },
  {
    id: 'line-2',
    pageNumber: 1,
    lineIndex: 1,
    text: '<script>alert(1)</script>',
    originalText: '<script>alert(1)</script>',
    isReviewed: false,
    confidence: 0.52,
    x1: 0.1,
    y1: 0.22,
    x2: 0.72,
    y2: 0.29,
  },
];

const samplePage: DocumentPageDto = {
  pageNumber: 1,
  width: 1000,
  height: 1400,
  imageUrl: '/api/documents/doc-1/pages/1/image',
  faceBoxes: [{ x1: 0.05, y1: 0.2, x2: 0.3, y2: 0.55 }],
  tables: [],
  lines: sampleLines,
};

function StudioHarness({
  lockedByOtherUsername = null,
}: {
  lockedByOtherUsername?: string | null;
}) {
  const [hoveredLineIndex, setHoveredLineIndex] = useState<number | null>(null);
  const [editedTexts, setEditedTexts] = useState<Record<string, string>>({
    'line-1': sampleLines[0].text,
    'line-2': sampleLines[1].text,
  });

  return (
    <div>
      <InteractivePageCanvas
        page={samplePage}
        pageCount={1}
        currentPage={1}
        onPageChange={vi.fn()}
        accessToken="jwt-test-token"
        hoveredLineIndex={hoveredLineIndex}
        onHoverLine={setHoveredLineIndex}
      />
      <OcrLinesEditor
        lines={sampleLines}
        editedTexts={editedTexts}
        onChangeLine={(id, text) => setEditedTexts((prev) => ({ ...prev, [id]: text }))}
        hoveredLineIndex={hoveredLineIndex}
        onHoverLine={setHoveredLineIndex}
        disabled={Boolean(lockedByOtherUsername)}
        lockedByOtherUsername={lockedByOtherUsername}
        onSave={vi.fn()}
      />
    </div>
  );
}

describe('Document Studio interactive components', () => {
  it('renders SVG OCR and face boxes, syncs hover bidirectionally without mutating text or injecting HTML', () => {
    const { container } = render(<StudioHarness />);

    const box0 = screen.getByTestId('ocr-box-0');
    const box1 = screen.getByTestId('ocr-box-1');
    const faceBox0 = screen.getByTestId('face-box-0');
    expect(box0).toBeInTheDocument();
    expect(box1).toBeInTheDocument();
    expect(faceBox0).toBeInTheDocument();
    expect(screen.getByText('Face')).toBeInTheDocument();

    const img = screen.getByRole('img', { name: /document page 1/i });
    expect(img).toHaveAttribute('src', '/api/documents/doc-1/pages/1/image?access_token=jwt-test-token');

    // Hover SVG box 1 -> highlights corresponding editor row without mutating XSS-like text
    fireEvent.mouseEnter(box1);
    const row1 = screen.getByTestId('ocr-line-row-1');
    expect(row1).toHaveAttribute('data-highlighted', 'true');

    const input1 = screen.getByDisplayValue('<script>alert(1)</script>') as HTMLInputElement;
    expect(input1.value).toBe('<script>alert(1)</script>');
    expect(container.querySelector('script')).toBeNull();
    expect(input1.value).not.toContain('<span');

    // Leave box 1, then hover editor row 0 -> highlights SVG box 0
    fireEvent.mouseLeave(box1);
    expect(row1).toHaveAttribute('data-highlighted', 'false');

    const row0 = screen.getByTestId('ocr-line-row-0');
    fireEvent.mouseEnter(row0);
    expect(box0).toHaveAttribute('data-highlighted', 'true');
  });

  it('shows what was read for corrected lines only', () => {
    render(<StudioHarness />);
    expect(screen.getByText('Read as: DRIVER L1CENSE')).toBeInTheDocument();
    expect(screen.getAllByText(/^Read as:/)).toHaveLength(1);
  });

  it('edits single-value fields, keeps the form open on failure, and undoes corrections', async () => {
    const onSaveField = vi.fn().mockResolvedValueOnce(false).mockResolvedValue(true);
    render(
      <ExtractedFieldsPanel
        customFields={[{ id: 'c1', name: 'Rent', type: 'Number', value: '1234.50', isCorrected: false }]}
        extractedFields={{ full_name: 'Jhon', id_number: '1', dates_found: ['2020-01-01'] }}
        correctedFields={['id_number']}
        disabled={false}
        onSaveField={onSaveField}
      />,
    );
    expect(screen.queryByRole('button', { name: 'Edit Dates found' })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Edit Full name' }));
    fireEvent.change(screen.getByLabelText('Full name'), { target: { value: 'John' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByLabelText('Full name')).not.toBeInTheDocument());
    expect(onSaveField).toHaveBeenLastCalledWith('full_name', 'John');

    fireEvent.click(screen.getByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(onSaveField).toHaveBeenLastCalledWith('id_number', null));
  });

  it('disables line inputs and save button and displays Locked by username when locked by another user', () => {
    render(<StudioHarness lockedByOtherUsername="alice" />);

    expect(screen.getByText(/Locked by alice/i)).toBeInTheDocument();
    const input0 = screen.getByDisplayValue('DRIVER LICENSE');
    const input1 = screen.getByDisplayValue('<script>alert(1)</script>');
    expect(input0).toBeDisabled();
    expect(input1).toBeDisabled();

    const saveButton = screen.getByRole('button', { name: /save changes/i });
    expect(saveButton).toBeDisabled();
  });

  it('shows tables with corrected text and leads from a cell to its line', () => {
    const onSelectLine = vi.fn();
    const [first, second] = samplePage.lines;
    const table = { box: samplePage.faceBoxes[0], rows: [[[first.lineIndex], [second.lineIndex]], [[], []]] };
    render(
      <TablesPanel
        pages={[{ ...samplePage, tables: [table] }]}
        editedTexts={{ [first.id]: 'Corrected' }}
        currentPage={1}
        onHoverLine={vi.fn()}
        onSelectLine={onSelectLine}
        onDownload={vi.fn()}
      />,
    );
    expect(screen.getAllByRole('cell')).toHaveLength(4);
    fireEvent.click(screen.getByRole('button', { name: 'Corrected' }));
    expect(onSelectLine).toHaveBeenCalledWith(1, first.lineIndex);
  });

  it('explains codes and links only to web addresses', () => {
    const box = { x1: 0, y1: 0, x2: 0.1, y2: 0.1 };
    const code = { pageNumber: 1, format: 'QR Code', fields: {}, problems: [], box };
    render(
      <CodesPanel
        codes={[
          {
            ...code,
            kind: 'payment',
            text: 'K:PR',
            fields: { account: '160-123456-54', amount: '1234.50', currency: 'RSD' },
            problems: ['account'],
          },
          { ...code, kind: 'fiscal_receipt', text: 'https://suf.purs.gov.rs/v/?vl=abc' },
          { ...code, kind: 'link', text: 'javascript:alert(1)' },
        ]}
      />,
    );
    expect(screen.getByText('160-123456-54')).toHaveTextContent('The check digits do not add up.');
    expect(screen.getByText(/RSD$/)).toHaveTextContent('1,234.50 RSD');
    const links = screen.getAllByRole('link');
    expect(links).toHaveLength(1);
    expect(links[0]).toHaveAttribute('href', 'https://suf.purs.gov.rs/v/?vl=abc');
    expect(links[0]).toHaveAttribute('rel', 'noopener noreferrer');
  });

  it('renders ClassificationCard probabilities, explainability signals/tokens, and fires onConfirmType', async () => {
    const onConfirmType = vi.fn();

    render(
      <ClassificationCard
        predictedType="IdCard"
        confirmedType={null}
        isConfirmed={false}
        probabilities={{ IdCard: 0.91, Document: 0.06, Form: 0.03 }}
        explainability={{
          signals: ['has_face_detected', 'id_keywords_matched'],
          topTokens: ['driver', 'license', 'dob'],
        }}
        modelVersion="v2"
        disabled={false}
        onConfirmType={onConfirmType}
      />,
    );

    expect(screen.getAllByText('91.0%').length).toBeGreaterThanOrEqual(1);
    expect(screen.getByText('has_face_detected')).toBeInTheDocument();
    expect(screen.getByText('id_keywords_matched')).toBeInTheDocument();
    expect(screen.getByText('driver')).toBeInTheDocument();
    expect(screen.getByText('license')).toBeInTheDocument();

    const select = screen.getByLabelText(/correct type/i);
    fireEvent.change(select, { target: { value: 'Form' } });

    const confirmBtn = screen.getByRole('button', { name: /confirm type/i });
    fireEvent.click(confirmBtn);

    expect(onConfirmType).toHaveBeenCalledTimes(1);
    expect(onConfirmType).toHaveBeenCalledWith('Form');
  });
});
