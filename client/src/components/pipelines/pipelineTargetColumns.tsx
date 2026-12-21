// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TableColumnsType } from 'antd';
import type { useTranslation } from 'react-i18next';
import type { PipelineProject } from '../../api/hooks/pipelines.ts';
import type { PipelineTarget } from '../../api/hooks/pipelineTargets.ts';
import { TargetCaveCell } from './TargetCaveCell.tsx';

type Translate = ReturnType<typeof useTranslation>['t'];

/** The targets table's binding column: the cave each target publishes to, with binding and unbinding. */
export function targetBindingColumns(t: Translate, project: PipelineProject): TableColumnsType<PipelineTarget> {
  return [
    {
      key: 'cave',
      title: t('pipelines.targets.caveColumn'),
      render: (_: unknown, target: PipelineTarget) => <TargetCaveCell project={project} target={target} />,
    },
  ];
}
