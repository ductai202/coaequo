
import { expect, test } from '@playwright/test';
import { pageOf, setupApi } from './support';

for (const width of [320, 390, 768, 1024, 1440]) {
  for (const lang of ['EN', 'VI']) {
    test(`dataset workbench fits ${width}px and supports keyboard in ${lang}`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      const check = await setupApi(page, {
        'GET /connections': pageOf([]),
        'GET /datasets': pageOf([{ id: 'synthetic-id-long-enough-to-wrap', name: 'Synthetic learner dataset (public test fixture)', sourceConnectionId: 'source' }]),
      });
      const pageErrors: string[] = [];
      page.on('pageerror', error => pageErrors.push(error.message));
      await page.goto('/datasets');
      await page.getByRole('button', { name: lang, exact: true }).click();
      await expect(page.getByRole('heading', { level: 1 })).toHaveText(lang === 'VI' ? 'Bộ dữ liệu' : 'Datasets');
      await expect(page.getByRole('link', { name: 'Synthetic learner dataset (public test fixture)' })).toBeVisible();
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth);
      expect(overflow).toBe(false);
      await page.getByRole('link', { name: lang === 'VI' ? 'Bỏ qua đến nội dung' : 'Skip to content' }).focus();
      await page.keyboard.press('Enter');
      await expect(page.locator('main')).toBeFocused();
      if (width <= 860) {
        await expect(page.getByRole('navigation')).toHaveCount(0);
        await page.getByRole('button', { name: 'Menu' }).click();
        await expect(page.getByRole('navigation')).toBeVisible();
      }
      expect(pageErrors).toEqual([]);
      check();
    });
  }
}
