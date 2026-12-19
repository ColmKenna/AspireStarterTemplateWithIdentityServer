import { ReactNode } from 'react';

export interface SkipLinkProps {
  targetId?: string;
  children?: ReactNode;
}

export function SkipLink({
  targetId = 'main-content',
  children = 'Skip to main content'
}: SkipLinkProps) {
  function handleClick() {
    const target = document.getElementById(targetId);
    if (target) {
      target.focus();
    }
  }

  return (
    <a className="skip-link" href={`#${targetId}`} onClick={handleClick}>
      {children}
    </a>
  );
}
