import type { ReactNode } from 'react';
import './Table.css';

export interface Column<T> {
  key: string;
  header: ReactNode;
  render: (row: T) => ReactNode;
  align?: 'start' | 'end';
  /** Hide this column around phone widths; put its content elsewhere if it matters. */
  hideOnPhone?: boolean;
  /** Makes the cell a row header for screen readers. Use it for the name column. */
  rowHeader?: boolean;
}

interface TableProps<T> {
  /** Describes the table for assistive technology. */
  caption: string;
  captionHidden?: boolean;
  columns: readonly Column<T>[];
  rows: readonly T[];
  rowKey: (row: T) => string;
  /** Marks each row with the record it shows (`data-record-id`), so a list can return to it. */
  rowRecordId?: (row: T) => string;
}

/** A compact data table with aligned columns and tabular numbers. */
export function Table<T>({
  caption,
  captionHidden = true,
  columns,
  rows,
  rowKey,
  rowRecordId,
}: TableProps<T>) {
  const cellClass = (column: Column<T>) =>
    [column.align === 'end' && 'cell-end', column.hideOnPhone && 'cell-phone-hidden']
      .filter(Boolean)
      .join(' ') || undefined;

  return (
    <div className="table-scroll">
      <table className="table">
        <caption className={captionHidden ? 'visually-hidden' : 'table-caption'}>{caption}</caption>
        <thead>
          <tr>
            {columns.map((column) => (
              <th key={column.key} scope="col" className={cellClass(column)}>
                {column.header}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={rowKey(row)} data-record-id={rowRecordId?.(row)}>
              {columns.map((column) =>
                column.rowHeader ? (
                  <th key={column.key} scope="row" className={cellClass(column)}>
                    {column.render(row)}
                  </th>
                ) : (
                  <td key={column.key} className={cellClass(column)}>
                    {column.render(row)}
                  </td>
                ),
              )}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
