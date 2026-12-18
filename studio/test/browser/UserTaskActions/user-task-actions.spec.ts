import { expect, request as playwrightRequest, test } from '@playwright/test';
import type { APIRequestContext, Locator, Page } from '@playwright/test';
import { randomUUID } from 'node:crypto';

const studioUrl = process.env.USER_TASK_E2E_STUDIO_URL;
const backendUrl = process.env.USER_TASK_E2E_BACKEND_URL?.replace(/\/+$/, '');
const username = process.env.USER_TASK_E2E_ADMIN_USERNAME;
const password = process.env.USER_TASK_E2E_ADMIN_PASSWORD;

test.skip(!studioUrl || !backendUrl || !username || !password,
  'Set USER_TASK_E2E_STUDIO_URL, USER_TASK_E2E_BACKEND_URL, USER_TASK_E2E_ADMIN_USERNAME and USER_TASK_E2E_ADMIN_PASSWORD to run the real-host user task tests.');

const localHosts = new Set(['localhost', '127.0.0.1', '[::1]', '::1']);

function assertLocal(value: string | undefined, name: string): void {
  const hostname = new URL(value ?? '').hostname;
  if (!localHosts.has(hostname))
    throw new Error(`${name} must point to a local development host.`);
}

async function signInToCore(request: APIRequestContext): Promise<Record<string, string>> {
  const response = await request.post(`${backendUrl}/identity/login`, { data: { username, password } });
  const body = await response.json().catch(() => ({})) as { isAuthenticated?: boolean; accessToken?: string };
  if (response.status() !== 200 || body.isAuthenticated !== true || !body.accessToken)
    throw new Error(`Core login failed with status ${response.status()}.`);
  return { Authorization: `Bearer ${body.accessToken}` };
}

type ActionDefinition = { key: string; label?: string };

// The editor writes a JSON array, but Core stores a Literal as its JSON text and returns a string after a save.
// The assertion therefore compares the meaning (the parsed JSON), whichever form comes back.
function readActions(definition: any): ActionDefinition[] {
  const input = definition?.root?.activities?.[0]?.actionDefinitions;
  expect(input?.expression?.type).toBe('Literal');
  const value = input.expression.value;
  return typeof value === 'string' ? JSON.parse(value) : value;
}

async function signInToStudio(page: Page): Promise<void> {
  await page.goto('/login');
  await page.getByLabel('User name').fill(username!);
  await page.getByLabel('Password').fill(password!);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page).not.toHaveURL(/\/login(?:$|[?#])/);
}

function actionsTable(page: Page): Locator {
  return page.locator('table.mud-table-root')
    .filter({ has: page.locator('th', { hasText: 'Key' }) })
    .filter({ has: page.locator('th', { hasText: 'Label' }) });
}

// Adds a row through the editor and confirms it. The first cell of an editing row holds the confirm button, then the cancel button.
async function addAction(page: Page, key: string, label?: string): Promise<void> {
  const table = actionsTable(page);
  await page.getByTestId('user-task-actions-add').click();
  const editingRow = table.locator('tbody tr').filter({ has: page.locator('td[data-label="Key"] input') });
  await expect(editingRow).toHaveCount(1);
  await editingRow.locator('td[data-label="Key"] input').fill(key);
  await editingRow.locator('td[data-label="Key"] input').press('Tab');
  if (label !== undefined) {
    await editingRow.locator('td[data-label="Label"] input').fill(label);
    await editingRow.locator('td[data-label="Label"] input').press('Tab');
  }
  await editingRow.locator('td').first().locator('button').first().click();
  await expect(editingRow).toHaveCount(0);
}

test('the flowchart designer edits the actions of a user task and saves them as JSON', async ({ page }) => {
  assertLocal(studioUrl, 'USER_TASK_E2E_STUDIO_URL');
  assertLocal(backendUrl, 'USER_TASK_E2E_BACKEND_URL');

  const api = await playwrightRequest.newContext({ ignoreHTTPSErrors: true, extraHTTPHeaders: { Accept: 'application/json' } });
  const headers = await signInToCore(api);
  const name = `user-task-actions-${randomUUID()}`;
  let definitionId: string | undefined;

  try {
    // A workflow with one user task and no actions, created through the API (no UI involved in the setup).
    const created = await api.post(`${backendUrl}/workflow-definitions`, {
      headers,
      data: {
        publish: false,
        model: {
          name,
          materializerName: 'Json',
          root: {
            id: 'root',
            type: 'Elsa.Flowchart',
            version: 1,
            activities: [{
              id: 'task1',
              type: 'Elsa.UserTask',
              version: 1,
              name: 'ApprovalTask',
              title: { typeName: 'String', expression: { type: 'Literal', value: 'Approve order' } }
            }],
            connections: []
          }
        }
      }
    });
    expect(created.status()).toBe(200);
    definitionId = (await created.json()).workflowDefinition.definitionId as string;

    await signInToStudio(page);
    await page.goto(`/workflows/definitions/${definitionId}/edit`);
    await page.getByText('ApprovalTask').first().click();

    // On a Core and Studio without the user-task-actions hint this input is a drop-down with no options, and this fails here.
    const add = page.getByTestId('user-task-actions-add');
    await expect(add).toBeVisible();
    await add.scrollIntoViewIfNeeded();
    await expect(page.getByTestId('user-task-actions-empty')).toBeVisible();

    await addAction(page, 'rejected');
    await addAction(page, 'approved', 'Approve');

    const rows = actionsTable(page).locator('tbody tr');
    await expect(rows).toHaveCount(2);
    await expect(rows.nth(0)).toContainText('rejected');
    await rows.nth(1).getByRole('button', { name: 'Move up' }).click();
    await expect(rows.nth(0)).toContainText('approved');
    await expect(rows.nth(1)).toContainText('rejected');

    // Every edit is written to the activity at once; the designer then saves it (auto-save is on by default).
    await expect.poll(async () => {
      const response = await api.get(`${backendUrl}/workflow-definitions/by-definition-id/${definitionId}?versionOptions=Latest`, { headers });
      if (response.status() !== 200)
        return undefined;
      try {
        return readActions(await response.json());
      } catch {
        return undefined;
      }
    }, { timeout: 30_000, message: 'The saved definition should hold the actions edited in Studio.' })
      .toEqual([{ key: 'approved', label: 'Approve' }, { key: 'rejected' }]);
  } finally {
    try {
      if (definitionId) {
        const deleted = await api.delete(`${backendUrl}/workflow-definitions/${definitionId}`, { headers });
        expect(deleted.status(), 'The workflow created by the test should be deleted.').toBe(204);
      }
    } finally {
      await api.dispose();
    }
  }
});
