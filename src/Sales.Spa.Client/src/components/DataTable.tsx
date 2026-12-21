import { ReactElement, ReactNode, memo } from 'react';

export interface DataTableColumn<T> {
  header: string;
  key?: string;
  cellClassName?: string;
  render: (row: T) => ReactNode;
}

export interface DataTableProps<T> {
  caption: string;
  columns: readonly DataTableColumn<T>[];
  rows: readonly T[];
  getRowKey: (row: T) => string;
  ariaLabelledBy?: string;
  className?: string;
  visuallyHiddenCaption?: boolean;
}

function DataTableComponent<T>({
  caption,
  columns,
  rows,
  getRowKey,
  ariaLabelledBy,
  className = 'table',
  visuallyHiddenCaption = true
}: DataTableProps<T>) {
  return (
    <div
      className="table-scroll"
      role="region"
      aria-labelledby={ariaLabelledBy}
      aria-label={ariaLabelledBy ? undefined : caption}
      tabIndex={0}
    >
      <table className={className}>
        <caption className={visuallyHiddenCaption ? 'sr-only' : undefined}>{caption}</caption>
        <thead>
          <tr>
            {columns.map((column) => (
              <th key={column.key ?? column.header} scope="col">
                {column.header}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={getRowKey(row)}>
              {columns.map((column) => (
                <td key={column.key ?? column.header} className={column.cellClassName}>
                  {column.render(row)}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

DataTableComponent.displayName = 'DataTable';

export const DataTable = memo(DataTableComponent) as <T>(
  props: DataTableProps<T>
) => ReactElement;
