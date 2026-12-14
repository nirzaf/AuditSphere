import { describe, expect, it } from 'vitest';
import { decodeChecklist } from './checklist';
const context = {
  clientId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
  generation: '9007199254740993',
  path: 'NEW_CLIENT',
  currentDecision: null,
  priorDecision: null,
  ready: false,
  canEdit: true,
  canReview: false,
  canDecide: false,
  canStartContinuance: false,
  questions: [],
  clearances: [],
  blockers: [{ kind: 'no-questions', message: 'No bank loaded', questionCode: null }],
};
describe('Acceptance workspace contract', () => {
  it('preserves exact generations and explicit blockers', () => {
    expect(decodeChecklist(context).generation).toBe('9007199254740993');
    expect(decodeChecklist(context).ready).toBe(false);
  });
  it('keeps legacy responses fail-closed and distinguishes skipped, negative and not-applicable answers', () => {
    const baseline = decodeChecklist(context);
    expect(baseline.evaluation.status).toBe('AMBER');
    expect(baseline.evaluation.score).toBeNull();
    expect(baseline.canManageScoring).toBe(false);
    const question = {
      code: 'CE-001', section: 'A', prompt: 'Question', category: 'Identity', answerType: 'BOOLEAN',
      templateVersion: '1', requiresEvidence: false, escalatesOnChange: false, adverse: false,
      revision: '0', evidence: null, priorAnswer: null, priorEvidence: null, answeredBy: null,
    };
    const decoded = decodeChecklist({
      ...context,
      questions: [
        { ...question, answer: null, answerState: 'UNANSWERED', applicabilityReason: null },
        { ...question, code: 'CE-002', answer: 'No', answerState: 'ANSWERED', applicabilityReason: null },
        { ...question, code: 'CE-003', answer: null, answerState: 'NOT_APPLICABLE', applicabilityReason: 'Outside scope' },
      ],
    });
    expect(decoded.questions.map((item) => item.answerState)).toEqual(['UNANSWERED', 'ANSWERED', 'NOT_APPLICABLE']);
    expect(decoded.questions[1].answer).toBe('No');
    expect(decoded.questions[2].applicabilityReason).toBe('Outside scope');
  });
  it('rejects numeric generations and malformed evidence', () => {
    expect(() => decodeChecklist({ ...context, generation: 1 })).toThrow();
    expect(() =>
      decodeChecklist({
        ...context,
        questions: [
          {
            code: 'CE-001',
            section: 'A',
            prompt: 'Question',
            category: 'Identity',
            answerType: 'BOOLEAN',
            requiresEvidence: true,
            escalatesOnChange: true,
            adverse: false,
            revision: '0',
            answer: 'Yes',
            evidence: {},
            priorAnswer: null,
            priorEvidence: null,
            answeredBy: null,
          },
        ],
      }),
    ).toThrow();
  });
  it('preserves a bounded prior-cycle evidence reference', () => {
    const question = {
      code: 'RV-001',
      section: 'R.1',
      prompt: 'Did management change?',
      category: 'Continuance',
      answerType: 'BOOLEAN',
      requiresEvidence: false,
      escalatesOnChange: true,
      adverse: false,
      revision: '0',
      answer: null,
      evidence: null,
      priorAnswer: 'No',
      priorEvidence: 'PRIOR-CYCLE-REVIEW-17',
      answeredBy: null,
    };
    expect(decodeChecklist({ ...context, questions: [question] }).questions[0].escalatesOnChange).toBe(true);
    expect(() => decodeChecklist({ ...context, questions: [{ ...question, escalatesOnChange: 'true' }] })).toThrow();
    expect(decodeChecklist({ ...context, questions: [question] }).questions[0].priorEvidence).toBe(
      'PRIOR-CYCLE-REVIEW-17',
    );
    expect(() =>
      decodeChecklist({
        ...context,
        questions: [{ ...question, priorEvidence: 'x'.repeat(501) }],
      }),
    ).toThrow();
  });
  it('decodes source policy and a resumable attachment deferral distinctly from answer state', () => {
    const question = {
      code: 'CE-001', section: 'A.1', prompt: 'Verify legal existence', category: 'Identity', answerType: 'BOOLEAN',
      templateVersion: '1.1', requiresEvidence: true, escalatesOnChange: false, adverse: false,
      answer: null, answerState: 'UNANSWERED', evidence: null, applicabilityReason: null,
      revision: '0', priorAnswer: null, priorEvidence: null, answeredBy: null,
      questionRequirement: 'REQUIRED', attachmentRequirement: 'REQUIRED',
      answerRiskTreatment: 'MANDATORY_FAVORABLE_RED', evidenceRevision: '1',
      attachment: {
        id: 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb', revision: '1', action: 'SKIPPED', fileName: null,
        contentSha256: null, byteCount: null, skipReason: 'Registry extract will be attached after client follow-up.',
        createdAt: '2026-12-14T12:00:00Z',
      },
    };
    const decoded = decodeChecklist({ ...context, questions: [question] });
    expect(decoded.questions[0].questionRequirement).toBe('REQUIRED');
    expect(decoded.questions[0].attachmentRequirement).toBe('REQUIRED');
    expect(decoded.questions[0].answerRiskTreatment).toBe('MANDATORY_FAVORABLE_RED');
    expect(decoded.questions[0].answerState).toBe('UNANSWERED');
    expect(decoded.questions[0].attachment?.action).toBe('SKIPPED');
    expect(decoded.questions[0].attachment?.skipReason).toContain('after client follow-up');
    expect(() => decodeChecklist({ ...context, questions: [{ ...question, attachmentRequirement: 'RECOMMENDED' }] })).toThrow();
  });
});

describe('Assessment context bounds', () => {
  it.each(['0', '01', '9223372036854775808', '9999999999999999999'])(
    'refuses unsafe generation %s',
    (generation) => {
      expect(() => decodeChecklist({ ...context, generation })).toThrow();
    },
  );
  it('refuses unsupported professional decisions', () => {
    expect(() =>
      decodeChecklist({ ...context, currentDecision: 'AutomaticallyAccepted' }),
    ).toThrow();
  });
});
