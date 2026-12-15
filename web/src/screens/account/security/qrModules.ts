import qrcode from 'qrcode-generator';

/** The modules of a QR code for the value, row by row. Runs in the browser; the value never leaves it. */
export function qrModules(value: string): boolean[][] {
  const code = qrcode(0, 'M');
  code.addData(value, 'Byte');
  code.make();
  const size = code.getModuleCount();
  return Array.from({ length: size }, (_, row) =>
    Array.from({ length: size }, (_, column) => code.isDark(row, column)),
  );
}
