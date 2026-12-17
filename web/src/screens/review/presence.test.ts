import { describe, expect, it } from 'vitest';
import { presenceText } from './usePresence';

describe('presence in the review queue (decision record 0028 #9)', () => {
  it('names other reviewers', () => {
    expect(presenceText([{ username: 'moira' }], 'tomas')).toBe('Being reviewed by moira');
  });

  it('says "You are reviewing this" for the viewer’s own presence', () => {
    expect(presenceText([{ username: 'moira' }], 'moira')).toBe('You are reviewing this');
  });

  it('names the others beside the viewer', () => {
    expect(presenceText([{ username: 'moira' }, { username: 'tomas' }], 'moira')).toBe(
      'You are reviewing this, together with tomas',
    );
  });
});
