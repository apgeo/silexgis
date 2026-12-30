// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import i18n from '../../i18n';

type Translate = ReturnType<typeof useTranslation>['t'];

/**
 * What a request about a linked repository or a build — saving, building, stopping, running again —
 * can be refused with, in the words of somebody who has to act on it. Anything not listed falls
 * back to a general sentence.
 *
 * Exported so the wording can be checked against both locales: the keys are looked up through a
 * variable, which hides every one of them from the scan that catches a key nobody translated.
 */
export const PIPELINE_REQUEST_ERROR_KEYS: Record<string, string> = {
  'pipeline_run.not_found': 'pipelines.refusals.runNotFound',
  'pipeline_step.not_found': 'pipelines.refusals.stepNotFound',
  'pipeline_run.not_active': 'pipelines.refusals.notActive',
  'pipeline_run.not_finished': 'pipelines.refusals.notFinished',
  'pipeline_run.nothing_to_retry': 'pipelines.refusals.nothingToRetry',
  'pipeline_run.step_unknown': 'pipelines.refusals.stepUnknown',
  'pipeline_run.not_retryable': 'pipelines.refusals.notRetryable',
  'pipeline_run.superseded': 'pipelines.refusals.superseded',
  'pipeline_commands.not_offered': 'pipelines.commands.notOffered',
  'pipeline_commands.confirmation_required': 'pipelines.commands.confirmationRequired',
  'access.forbidden': 'pipelines.refusals.forbidden',
  'pipeline_run.keep_limit': 'pipelines.refusals.keepLimit',
  'pipeline_run.join_trial': 'pipelines.refusals.joinTrial',
  'pipeline_run.map_not_too_large': 'pipelines.refusals.mapNotTooLarge',
  'pipeline_run.no_scale_fits': 'pipelines.refusals.noScaleFits',
  'pipeline_run.trial_unavailable': 'pipelines.refusals.trialUnavailable',
  'pipeline_run.trial_scale_not_smaller': 'pipelines.refusals.trialScaleNotSmaller',
  'pipeline_run.not_a_trial': 'pipelines.refusals.notATrial',
  'pipeline_run.trial_not_drawn': 'pipelines.refusals.trialNotDrawn',
  'pipeline_run.scale_in_repository': 'pipelines.refusals.scaleInRepository',
  'pipeline_run.scale_not_in_settings': 'pipelines.refusals.scaleNotInSettings',
  'pipeline_project.kept_builds': 'pipelines.refusals.keptBuilds',
  'pipeline_project.busy': 'pipelines.busy',
  'pipeline_project.not_found': 'pipelines.refusals.projectNotFound',
  'pipeline.disabled': 'pipelines.refusals.disabled',
  'acl.forbidden': 'pipelines.refusals.forbidden',
  'pipeline_project.cave_write_required': 'pipelines.rights.caveWriteRequired',
  'pipeline_project.owner_unconfirmed': 'pipelines.rights.ownerUnconfirmed',
  'pipeline_project.hand_over_exceeds': 'pipelines.rights.handOverExceeds',
  'pipeline_project.owner_unfit': 'pipelines.rights.ownerUnfit',
  'pipeline_project.audience_manage_required': 'pipelines.rights.audienceManageRequired',
  'pipeline_project.caving_group_unknown': 'pipelines.audience.clubUnknown',
  'pipeline_template.retired': 'pipelines.templateErrors.retired',
  'access.caving_group_binding_forbidden': 'pipelines.audience.bindingForbidden',
  'pipeline_webhook.not_found': 'pipelines.webhooks.notFound',
  'pipeline_webhook.key_taken': 'admin.pipelines.webhooks.errors.key_taken',
  'pipeline_webhook.address_invalid': 'admin.pipelines.webhooks.errors.address_invalid',
  'pipeline_webhook.address_internal': 'admin.pipelines.webhooks.errors.address_internal',
  'pipeline_webhook.scope_invalid': 'admin.pipelines.webhooks.errors.scope_invalid',
  'pipeline_webhook.inactive': 'admin.pipelines.webhooks.errors.inactive',
  'pipeline_webhook.check_too_soon': 'admin.pipelines.webhooks.errors.check_too_soon',
  'pipeline_webhook.secret_unreadable': 'admin.pipelines.webhooks.errors.secret_unreadable',
  'pipeline_share.not_found': 'pipelines.share.refusals.not_found',
  'pipeline_share.switched_off': 'pipelines.share.refusals.switched_off',
  'pipeline_share.cave_protected': 'pipelines.share.refusals.cave_protected',
  'pipeline_share.cave_gone': 'pipelines.share.refusals.cave_gone',
  'pipeline_share.protected_caves_changed': 'pipelines.share.refusals.protected_caves_changed',
  'pipeline_share.version_fixed': 'pipelines.share.refusals.version_fixed',
  'pipeline_share.version_not_available': 'pipelines.share.refusals.version_not_available',
  'pipeline_share.cave_share_required': 'pipelines.share.refusals.cave_share_required',
  'pipeline_share.automatic_publishing': 'pipelines.share.refusals.automatic_publishing',
  'pipeline_share.caves_changed': 'pipelines.share.refusals.caves_changed',
  'pipeline_share.item_not_published': 'pipelines.share.refusals.item_not_published',
  'pipeline_share.item_not_shareable': 'pipelines.share.refusals.item_not_shareable',
  'pipeline_share.expiry_invalid': 'pipelines.share.refusals.expiry_invalid',
  'pipeline_share.acknowledgement_required': 'pipelines.share.refusals.acknowledgement_required',
  'pipeline_share.closed': 'pipelines.share.refusals.closed',
  'pipeline_share.not_openable': 'pipelines.share.refusals.not_openable',
  'pipeline_share.changed_since_seen': 'pipelines.share.refusals.changed_since_seen',
  'pipeline_scan.not_found': 'pipelines.scans.refusals.not_found',
  'pipeline_scan.name_taken': 'pipelines.scans.refusals.name_taken',
  'pipeline_scan.named_already': 'pipelines.scans.refusals.named_already',
  'pipeline_scan.too_many': 'pipelines.scans.refusals.too_many',
  'pipeline_scan.target_unknown': 'pipelines.scans.refusals.target_unknown',
  'pipeline_scan.from_file': 'pipelines.scans.refusals.from_file',
  // A repository on the installation's own git server, made or attached with a link.
  'pipeline_project.repository_name_unavailable': 'pipelines.link.refusals.repositoryNameUnavailable',
  'pipeline_project.repository_limit': 'pipelines.link.refusals.repositoryLimit',
  'pipeline_project.repository_name_invalid': 'pipelines.link.refusals.repositoryNameInvalid',
  'pipeline_project.repository_not_found': 'pipelines.link.refusals.repositoryNotFound',
  'pipeline_project.hosted_source_fixed': 'pipelines.link.refusals.hostedSourceFixed',
  'pipeline_project.source_ambiguous': 'pipelines.link.refusals.sourceAmbiguous',
  'pipeline_project.not_hosted': 'pipelines.link.refusals.notHosted',
  'pipeline_project.protection_needs_drafts': 'pipelines.link.protectBranchLater',
  // A build's file saved as a document of the cave.
  'pipeline_artefact.not_found': 'pipelines.fileNoLongerThere',
  'pipeline_artefact.not_an_output': 'pipelines.saveDocument.refusals.notAnOutput',
  'pipeline_artefact.document_not_found': 'pipelines.saveDocument.refusals.documentNotFound',
  'pipeline_artefact.cave_not_covered': 'pipelines.saveDocument.refusals.caveNotCovered',
  'pipeline.git_server_address': 'pipelines.link.refusals.gitServerAddress',
  'git_server.not_enabled': 'gitAccess.problems.serverNotEnabled',
  'git_server.unreachable': 'gitAccess.problems.unreachable',
  'git_server.in_use': 'gitAccess.problems.inUse',
};

/**
 * The sentence for a refused request about a build. The keep limit's sentence names the limit the
 * refusal carries, so it says what the server counted, whatever this client was built with.
 */
export function pipelineRequestErrorText(error: unknown, t: Translate): string {
  const code = error instanceof ApiError ? error.code : undefined;
  const key = code ? PIPELINE_REQUEST_ERROR_KEYS[code] : undefined;
  if (!key) {
    return code && i18n.exists(publishCodeKey(code)) ? t(publishCodeKey(code)) : t('common.saveFailed');
  }
  const limit = error instanceof ApiError ? error.problem?.['limit'] : undefined;
  // A share that cannot be opened names the state that keeps it closed.
  const state = error instanceof ApiError ? error.problem?.['state'] : undefined;
  return t(key, {
    max: typeof limit === 'number' ? limit : 10,
    state: typeof state === 'string' ? t(`pipelines.share.state.${state}`) : '',
  });
}

/** The part of a code after its area, which names its sentence: `pipeline.git_auth` → `git_auth`. */
export const codeTail = (code: string) => code.slice(code.indexOf('.') + 1);

/**
 * Why a build or a step failed, or what is wrong in a pipeline file, translated by its code; the
 * server's own sentence (always SilexGIS's words, in English) where this client has none.
 *
 * The server's sentence is shown as it is, never handed to the translator as a default: that would
 * read `{{…}}` and `$t(…)` in it as placeholders and nested keys, and a problem's sentence can
 * quote a key name taken from the repository's pipeline file.
 */
export function pipelineErrorText(code: string, message: string | null | undefined, t: Translate): string {
  return byCode(`pipelines.errors.${codeTail(code)}`, message ?? code, t);
}

/** What a build's plan says the reader should know, translated by its code; the server's sentence as it is otherwise. */
export function pipelineWarningText(code: string, message: string, t: Translate): string {
  return byCode(`pipelines.warnings.${codeTail(code)}`, message, t);
}

const byCode = (key: string, fallback: string, t: Translate): string => (i18n.exists(key) ? t(key) : fallback);

/**
 * The translation key of a step's name: a step made for one of a pipeline file's targets carries
 * the target after a dot (`compile.main`), and is named as the kind of step it is.
 */
export const stepNameKey = (stepId: string) => {
  const dot = stepId.indexOf('.');
  return dot < 0 ? stepId : stepId.slice(0, dot);
};

/**
 * The key of the sentence for a code a publication, a release or "latest" answers — refused, paused
 * or withheld: the code's area and its name, nested (`pipeline_publish.entity_busy` →
 * `pipelines.publishCodes.pipeline_publish.entity_busy`), so the two locale files list them as the
 * server declares them.
 */
export const publishCodeKey = (code: string) => `pipelines.publishCodes.${code}`;

/**
 * The sentence for a code a publication answers — why an output was withheld, why automatic
 * publishing paused, why a request was refused — in the reader's language; the code itself where
 * this client has no sentence, which a reader can still quote to an administrator.
 */
export function publishCodeText(code: string, t: Translate): string {
  return byCode(publishCodeKey(code), code, t);
}
