// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * karstnet's names of the figures it is compared on, each to the wording the cave page has for the
 * same figure, under `statistics.topology.<key>`. A name not listed here is shown as it came.
 */
export const KARSTNET_FIGURE_TEXT_KEYS: Record<string, string> = {
  'completeGraph.nodeCount': 'nodes',
  'completeGraph.edgeCount': 'edges',
  'completeGraph.componentCount': 'components',
  'reducedGraph.nodeCount': 'reducedNodes',
  'reducedGraph.edgeCount': 'reducedEdges',
  'reducedGraph.componentCount': 'reducedComponents',
  'reducedGraph.cyclomaticNumber': 'cyclomatic',
  'reducedGraph.extremityCount': 'extremities',
  'reducedGraph.junctionCount': 'junctions',
  'howard.alpha': 'alpha',
  'howard.beta': 'beta',
  'howard.gamma': 'gamma',
  'degree.mean': 'meanDegree',
  'degree.standardDeviation': 'degreeSpread',
  'degree.coefficientOfVariation': 'degreeVariation',
  'branches.count': 'branches',
  'branches.loopingCount': 'loopingBranches',
  'branches.minLengthM': 'shortestBranch',
  'branches.maxLengthM': 'longestBranch',
  'metrics.meanLengthM': 'meanBranchLength',
  'metrics.lengthCoefficientOfVariation': 'branchLengthVariation',
  'metrics.lengthEntropy': 'lengthEntropy',
  'metrics.orientationEntropy': 'orientationEntropy',
  'metrics.orientation3dEntropy': 'orientationEntropy3D',
  'metrics.meanTortuosity': 'tortuosity',
  'metrics.averageShortestPathLength': 'averagePath',
  'metrics.centralPointDominance': 'centralPointDominance',
  'metrics.correlationOfVertexDegree': 'degreeCorrelation',
  'graphLibraryOnly.averageClusteringCoefficient': 'clustering',
};

/** Why karstnet could not measure a survey, by the code the server gives, under `maintenance.karstnet.failures.<key>`. */
export const KARSTNET_FAILURE_TEXT_KEYS: Record<string, string> = {
  'karstnet.refused': 'refused',
  'karstnet.failed': 'failed',
  'karstnet.time_limit': 'timeLimit',
  'karstnet.unreadable': 'unreadable',
  'karstnet.too_large': 'tooLarge',
};
