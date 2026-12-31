
export function allows(actions: readonly string[] | null | undefined, action: string): boolean {
  return Array.isArray(actions) && actions.includes(action);
}

// The server validates returnUrl independently. This client also limits login links to workbench paths.
export function localReturnUrl(value: string | null): string {
  if (!value || value.length > 2048 || !value.startsWith('/') || value.startsWith('//')) return '/';
  const path = value.split(/[?#]/, 1)[0] ?? '';
  if (/[%][2][5f]|%5c/i.test(path) || /[\\\u0000-\u0020\u007f]/.test(value)) return '/';
  try {
    const url = new URL(decodeURI(value), 'https://workbench.invalid');
    if (url.origin !== 'https://workbench.invalid' || /^(?:\/api(?:\/|$)|\/signin(?:[-/]|$)|\/session-unavailable(?:\/|$))/i.test(url.pathname)) return '/';
    return value;
  } catch {
    return '/';
  }
}
