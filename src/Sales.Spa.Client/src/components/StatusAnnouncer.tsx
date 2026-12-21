import { Ref, memo, useCallback, useEffect, useImperativeHandle, useRef, useState } from 'react';

export interface StatusAnnouncerHandle {
  announce: (message: string) => void;
}

export interface StatusAnnouncerProps {
  ref?: Ref<StatusAnnouncerHandle>;
}

function StatusAnnouncerComponent({ ref }: StatusAnnouncerProps) {
  const [statusMessage, setStatusMessage] = useState<string>('');
  const statusFrameRef = useRef<number | null>(null);

  const announce = useCallback((message: string) => {
    if (statusFrameRef.current !== null) {
      window.cancelAnimationFrame(statusFrameRef.current);
      statusFrameRef.current = null;
    }

    setStatusMessage('');
    if (!message) {
      return;
    }

    statusFrameRef.current = window.requestAnimationFrame(() => {
      statusFrameRef.current = null;
      setStatusMessage(message);
    });
  }, []);

  useImperativeHandle(
    ref,
    () => ({
      announce
    }),
    [announce]
  );

  useEffect(() => {
    return () => {
      if (statusFrameRef.current !== null) {
        window.cancelAnimationFrame(statusFrameRef.current);
        statusFrameRef.current = null;
      }
    };
  }, []);

  return (
    <div className="visually-hidden" role="status" aria-live="polite" aria-atomic="true">
      {statusMessage}
    </div>
  );
}

StatusAnnouncerComponent.displayName = 'StatusAnnouncer';

export const StatusAnnouncer = memo(StatusAnnouncerComponent);
