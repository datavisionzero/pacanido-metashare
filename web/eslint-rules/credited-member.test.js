import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ESLint, RuleTester } from 'eslint';
import tseslint from 'typescript-eslint';
import { describe, expect, it } from 'vitest';
import creditedMember from './credited-member.js';

const webRoot = path.dirname(path.dirname(fileURLToPath(import.meta.url)));

RuleTester.describe = describe;
RuleTester.it = it;

const types = `
type Role = 'contributor' | 'moderator' | 'administrator';
type MemberRef = { username: string; pictureImageId: string | null; role?: Role | null };
type AuditActor = { username: string; deleted: boolean; pictureImageId?: string; role?: Role };
type DirectoryMember = { id: string; username: string; displayName: string | null; pictureImageId: string | null; role: Role };
type Account = { username: string };
declare const reviewer: MemberRef;
declare const maybe: MemberRef | null;
declare const actor: AuditActor;
declare const directory: DirectoryMember;
declare const account: Account;
declare function creditedName(member: MemberRef): string;
`;

const tester = new RuleTester({
  languageOptions: {
    parser: tseslint.parser,
    parserOptions: {
      projectService: { allowDefaultProject: ['*.ts'] },
      tsconfigRootDir: webRoot,
    },
  },
});

tester.run('credited-member', creditedMember, {
  valid: [
    { filename: 'credit.ts', code: `${types} export const text = creditedName(reviewer);` },
    {
      filename: 'credit.ts',
      code: `${types} export const same = reviewer.username === account.username;`,
    },
    {
      filename: 'credit.ts',
      code: `${types} export const other = maybe?.username !== account.username;`,
    },
    { filename: 'credit.ts', code: `${types} export const own = account.username;` },
    { filename: 'credit.ts', code: `${types} export const listed = directory.username;` },
  ],
  invalid: [
    {
      filename: 'credit.ts',
      code: `${types} export const text = reviewer.username;`,
      errors: [{ messageId: 'bareCredit' }],
    },
    {
      filename: 'credit.ts',
      code: `${types} export const text = \`Approved by \${maybe?.username ?? ''}\`;`,
      errors: [{ messageId: 'bareCredit' }],
    },
    {
      filename: 'credit.ts',
      code: `${types} export const text = actor.username;`,
      errors: [{ messageId: 'bareCredit' }],
    },
    {
      filename: 'credit.ts',
      code: `${types} const { username } = reviewer; export { username };`,
      errors: [{ messageId: 'bareCredit' }],
    },
  ],
});

describe('credits in the web app', () => {
  it('go through MemberName or creditedName everywhere', { timeout: 180_000 }, async () => {
    const eslint = new ESLint({
      cwd: webRoot,
      ruleFilter: ({ ruleId }) => ruleId === 'metashare/credited-member',
    });
    const results = await eslint.lintFiles(['src/**/*.{ts,tsx}']);
    const bypasses = results.flatMap((result) =>
      result.messages
        .filter((message) => message.ruleId === 'metashare/credited-member')
        .map((message) => `${path.relative(webRoot, result.filePath)}:${String(message.line)}`),
    );
    expect(bypasses).toEqual([]);
  });
});
