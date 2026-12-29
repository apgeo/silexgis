// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { Alert, Flex } from 'antd';

/**
 * Something a person should know about a release before publishing it. It stops nothing: what may
 * not be published is the preview's refusal, not a note.
 */
export interface PublishNote {
  /** Whose note it is, unique in the list: the checks', or another source's with what it is about. */
  key: string;
  level: 'success' | 'info' | 'warning';
  title: string;
  /** More than one line, under the title. */
  detail?: ReactNode;
}

/** The notes of every source on a release about to be published, in the order given; nothing for none. */
export default function PublishNotes({ notes }: { notes: readonly PublishNote[] }) {
  if (notes.length === 0) {
    return null;
  }
  return (
    <Flex vertical gap={8} data-testid="publish-notes">
      {notes.map((note) => (
        <Alert
          key={note.key}
          type={note.level}
          showIcon
          title={note.title}
          description={note.detail}
          data-testid={`publish-note-${note.key}`}
        />
      ))}
    </Flex>
  );
}
