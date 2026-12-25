# SPDX-License-Identifier: AGPL-3.0-or-later
"""The karst network figures, as the reference implementation (karstnet) computes them.

One home for two users: the worker, which measures every survey this installation reads, and
the developer's oracle, which writes the reference values the .NET suite is tested against. The
version the tests prove is then the version that runs.

Readings this file exists to pin, because both are readings of the published method that
the reference implementation settles and prose does not:

  * length entropy is a NORMALISED entropy over ten bins spanning the fixed range 0..100
    after the branch lengths are scaled by their own maximum, not a Shannon entropy over
    the observed values, and a single branch yields 0 rather than an undefined value;
  * orientation entropy is length-weighted over eighteen bins spanning the fixed range
    0..180, and it is computed over the COMPLETE graph's edges while every other metric
    here is computed over the reduced graph;
  * the three-dimensional orientation entropy is a third: each edge is read as a line
    (both of its directions are the same line), turned so it points down, and binned by
    compass bearing (36 bins over 0..360) inside dip bands of equal area on the
    hemisphere, with one more bin for the steepest lines — 1 + 36 x 5 = 181 bins, the
    entropy normalised by that count and weighted by the edge's 3D length.

Everything reported is read back off the reference objects rather than recomputed, except
the counts and ratios the reference only prints (they are recomputed here from the same
two graphs it prints them from) and the clustering coefficient, which the reference does
not define at all and which is therefore taken straight from the graph library and
labelled as such.
"""

import math

import networkx as nx
import numpy as np

import karstnet as kn


def _finite(value):
    """JSON has no NaN. A metric the reference leaves undefined is reported as null."""
    if value is None:
        return None
    number = float(value)
    return None if math.isnan(number) or math.isinf(number) else number


def _degree_summary(graph):
    degrees = np.array([d for _, d in graph.degree()], dtype=float)
    mean = float(np.mean(degrees))
    # ddof=1 throughout, matching the reference: these are sample estimates over one
    # surveyed network, not the population of every network that could have been surveyed.
    sd = float(np.std(degrees, ddof=1)) if degrees.size > 1 else 0.0
    histogram = {}
    for _, degree in graph.degree():
        histogram[str(degree)] = histogram.get(str(degree), 0) + 1
    return {
        "mean": mean,
        "standardDeviation": sd,
        "coefficientOfVariation": (sd / mean) if mean else 0.0,
        "histogram": dict(sorted(histogram.items(), key=lambda kv: int(kv[0]))),
    }


def build(stations, legs):
    """The reference implementation's graph of a network: station positions by index, and legs as
    pairs of those indices. Built directly rather than through its file readers, one of which
    cannot read a network of a single leg."""
    coordinates = {index: tuple(float(v) for v in position) for index, position in enumerate(stations)}
    return kn.KGraph([(int(a), int(b)) for a, b in legs], coordinates, verbose=False)


def figures(graph, raised=None):
    """Every reported figure of one network, by group.

    Each figure is computed on its own. One the reference cannot compute for this network (a
    ratio whose denominator is nought, a minimum over nothing) is null and is named in `raised`,
    so that one undefined figure does not take the rest of the network's with it.
    """
    def attempt(name, compute):
        try:
            return compute()
        except Exception as error:  # noqa: BLE001 - whatever the library raises, this figure is undefined
            if raised is not None:
                raised.append({"figure": name, "error": type(error).__name__})
            return None

    def value(name, compute):
        return _finite(attempt(name, compute))

    complete = graph.graph
    reduced = graph.graph_simpl

    node_count = nx.number_of_nodes(reduced)
    edge_count = nx.number_of_edges(reduced)
    component_count = nx.number_connected_components(reduced)
    cyclomatic = edge_count - node_count + component_count

    extremities = sum(1 for n in reduced.nodes() if reduced.degree(n) == 1)
    junctions = sum(1 for n in reduced.nodes() if reduced.degree(n) > 2)

    branch_lengths = np.asarray(graph.br_lengths, dtype=float)
    tortuosities = np.asarray(graph.br_tort, dtype=float)
    looping_branches = int(np.count_nonzero(np.isnan(tortuosities)))

    mean_degree, cv_degree = attempt("metrics.meanDegree", graph.mean_degree_and_CV) or (None, None)

    return {
        # The complete graph is every surveyed station and shot, after the graph library
        # has collapsed parallel edges. The reduced graph is that graph with every chain
        # of degree-2 stations contracted to a single branch. Almost every metric below
        # is a property of the reduced graph; the two entropies are the exception noted
        # in the module docstring.
        "completeGraph": {
            "nodeCount": nx.number_of_nodes(complete),
            "edgeCount": nx.number_of_edges(complete),
            "componentCount": nx.number_connected_components(complete),
        },
        "reducedGraph": {
            "nodeCount": node_count,
            "edgeCount": edge_count,
            "componentCount": component_count,
            "cyclomaticNumber": cyclomatic,
            "extremityCount": extremities,
            "junctionCount": junctions,
        },
        "howard": {
            "alpha": value("howard.alpha", lambda: cyclomatic / (2 * node_count - 5)),
            "beta": value("howard.beta", lambda: edge_count / node_count),
            "gamma": value("howard.gamma", lambda: edge_count / (3 * (node_count - 2))),
        },
        "degree": _degree_summary(reduced),
        "branches": {
            "count": int(branch_lengths.size),
            "loopingCount": looping_branches,
            "meanLengthM": value("branches.meanLengthM", graph.mean_length),
            "coefficientOfVariation": value("branches.coefficientOfVariation", graph.coef_variation_length),
            "minLengthM": _finite(branch_lengths.min()) if branch_lengths.size else None,
            "maxLengthM": _finite(branch_lengths.max()) if branch_lengths.size else None,
        },
        "metrics": {
            "meanLengthM": value("metrics.meanLengthM", graph.mean_length),
            "lengthCoefficientOfVariation": value("metrics.lengthCoefficientOfVariation", graph.coef_variation_length),
            "lengthEntropy": value("metrics.lengthEntropy", graph.length_entropy),
            "orientationEntropy": value("metrics.orientationEntropy", graph.orientation_entropy),
            # Over the complete graph's edges like the flat one, length-weighted, with the
            # reference's defaults: 36 compass bins times five equal-area dip bands plus one
            # cap for the near-vertical, 181 bins in all.
            "orientation3dEntropy": value("metrics.orientation3dEntropy", graph.orientation3d_entropy),
            "meanTortuosity": value("metrics.meanTortuosity", graph.mean_tortuosity),
            "averageShortestPathLength": value("metrics.averageShortestPathLength", graph.average_SPL),
            "centralPointDominance": value("metrics.centralPointDominance", graph.central_point_dominance),
            "meanDegree": _finite(mean_degree),
            "degreeCoefficientOfVariation": _finite(cv_degree),
            "correlationOfVertexDegree": value("metrics.correlationOfVertexDegree", graph.correlation_vertex_degree),
        },
        # Not a reference-implementation figure: it defines no clustering coefficient.
        # Taken from the graph library directly so the .NET implementation still has
        # something independent to be wrong against, and labelled so nobody later reads
        # it as part of the published method.
        "graphLibraryOnly": {
            "averageClusteringCoefficient": value(
                "graphLibraryOnly.averageClusteringCoefficient", lambda: nx.average_clustering(reduced)),
        },
    }
