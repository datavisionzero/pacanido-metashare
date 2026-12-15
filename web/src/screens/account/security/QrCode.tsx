import { useMemo } from 'react';
import { qrModules } from './qrModules';

const QUIET_ZONE = 4;

/**
 * A QR code drawn as SVG from the value, for example an authenticator enrollment URI. Dark modules on a light field
 * with the standard quiet zone, so phone cameras read it in either color scheme.
 */
export function QrCode({
  value,
  label,
  size = 196,
}: {
  value: string;
  label: string;
  size?: number;
}) {
  const path = useMemo(() => {
    const modules = qrModules(value);
    const parts: string[] = [];
    modules.forEach((row, y) =>
      row.forEach((dark, x) => {
        if (dark) parts.push(`M${x + QUIET_ZONE} ${y + QUIET_ZONE}h1v1h-1z`);
      }),
    );
    return { d: parts.join(''), extent: modules.length + QUIET_ZONE * 2 };
  }, [value]);

  return (
    <svg
      className="qr-code"
      role="img"
      aria-label={label}
      width={size}
      height={size}
      viewBox={`0 0 ${path.extent} ${path.extent}`}
      shapeRendering="crispEdges"
    >
      <rect width={path.extent} height={path.extent} fill="#ffffff" />
      <path d={path.d} fill="#000000" />
    </svg>
  );
}
