import { arr, decode, guid, instant, nat, nullable, obj, oneOf, str } from '../../core/decode';

export interface AcceptanceScoringRevision {
  id: string;
  bank: string;
  templateVersion: string;
  revision: number;
  requestId: string;
  createdByUserId: string;
  createdBy: string;
  rulesJson: string;
  rulesSha256: string;
  status: string;
  decisionRationale: string | null;
  decisionRequestId: string | null;
  decidedBy: string | null;
  decidedAt: string | null;
}

export interface AcceptanceScoringWorkspace {
  revisions: AcceptanceScoringRevision[];
  active: AcceptanceScoringRevision | null;
}

const revision = obj({
  id: guid,
  bank: oneOf('CE', 'RV'),
  templateVersion: str(50),
  revision: nat,
  requestId: guid,
  createdByUserId: guid,
  createdBy: str(300),
  rulesJson: str(100_000),
  rulesSha256: str(64),
  status: oneOf('DRAFT', 'APPROVE', 'RETIRE', 'ACTIVE'),
  decisionRationale: nullable(str(2000)),
  decisionRequestId: nullable(guid),
  decidedBy: nullable(str(300)),
  decidedAt: nullable(instant),
});
const workspace = obj({ revisions: arr(revision, 200), active: nullable(revision) });

export function decodeAcceptanceScoringWorkspace(value: unknown): AcceptanceScoringWorkspace {
  const result = decode(workspace, value);
  if (result.revisions.some((x) => x.revision < 1 || !/^[a-f0-9]{64}$/.test(x.rulesSha256) ||
        x.rulesJson.length === 0 || x.rulesJson.length > 100_000) ||
      new Set(result.revisions.map((x) => x.id.toLowerCase())).size !== result.revisions.length ||
      (result.active && result.active.status !== 'APPROVE' && result.active.status !== 'ACTIVE'))
    throw new Error('Invalid scoring workspace');
  return result;
}
