import {
  ButtonHTMLAttributes,
  FocusEvent,
  MouseEvent,
  Ref,
  memo,
  useCallback,
  useLayoutEffect,
  useRef
} from 'react';

export interface AsyncActionButtonProps
  extends Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'disabled'> {
  pending: boolean;
  pendingLabel: string;
  onUnmountFocusHandoff?: () => void;
  ref?: Ref<HTMLButtonElement>;
}

function AsyncActionButtonComponent({
  pending,
  pendingLabel,
  onUnmountFocusHandoff,
  onClick,
  onFocus,
  onBlur,
  'aria-disabled': ariaDisabled,
  children,
  ref,
  ...rest
}: AsyncActionButtonProps) {
  const buttonRef = useRef<HTMLButtonElement | null>(null);
  const hadFocusDuringPendingRef = useRef<boolean>(false);
  const onUnmountFocusHandoffRef = useRef<(() => void) | undefined>(onUnmountFocusHandoff);
  onUnmountFocusHandoffRef.current = onUnmountFocusHandoff;

  const setMergedRef = useCallback(
    (node: HTMLButtonElement | null) => {
      buttonRef.current = node;
      if (typeof ref === 'function') {
        ref(node);
      } else if (ref) {
        ref.current = node;
      }
    },
    [ref]
  );

  useLayoutEffect(() => {
    if (pending) {
      if (buttonRef.current !== null && document.activeElement === buttonRef.current) {
        hadFocusDuringPendingRef.current = true;
      }
    } else {
      hadFocusDuringPendingRef.current = false;
    }
  }, [pending]);

  useLayoutEffect(() => {
    const mountedButton = buttonRef.current;
    return () => {
      const handoff = onUnmountFocusHandoffRef.current;
      if (!handoff) return;

      const active = document.activeElement;
      const isButtonFocused = mountedButton !== null && active === mountedButton;
      const droppedToBody =
        hadFocusDuringPendingRef.current &&
        (active === null || active === document.body);

      if (!isButtonFocused && !droppedToBody) {
        return;
      }

      queueMicrotask(() => {
        const currentActive = document.activeElement;
        if (
          currentActive === null ||
          currentActive === document.body ||
          currentActive === mountedButton
        ) {
          handoff();
        }
      });
    };
  }, []);

  function handleClick(event: MouseEvent<HTMLButtonElement>) {
    if (pending) {
      event.preventDefault();
      return;
    }
    if (buttonRef.current !== null && document.activeElement === buttonRef.current) {
      hadFocusDuringPendingRef.current = true;
    }
    onClick?.(event);
  }

  function handleFocus(event: FocusEvent<HTMLButtonElement>) {
    if (pending) {
      hadFocusDuringPendingRef.current = true;
    }
    onFocus?.(event);
  }

  function handleBlur(event: FocusEvent<HTMLButtonElement>) {
    hadFocusDuringPendingRef.current = false;
    onBlur?.(event);
  }

  return (
    <button
      {...rest}
      ref={setMergedRef}
      aria-disabled={pending ? 'true' : ariaDisabled}
      onClick={handleClick}
      onFocus={handleFocus}
      onBlur={handleBlur}
    >
      {pending ? pendingLabel : children}
    </button>
  );
}

AsyncActionButtonComponent.displayName = 'AsyncActionButton';

export const AsyncActionButton = memo(AsyncActionButtonComponent);
