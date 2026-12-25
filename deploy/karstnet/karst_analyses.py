# SPDX-License-Identifier: AGPL-3.0-or-later
"""The analyses somebody asks for of one survey's passage network, by karstnet.

Each takes the network and its parameters, already checked by the application, and answers with the
headline figure, the curve it was read off and what of the network it covers. All of them are
defined for one connected network, so a survey in several pieces is measured over its largest piece
by stations, and the answer says how much that left out.

Leg conductances, where an analysis needs them, are one of two readings:
  * "length": one over the leg's length, as if every passage had the same bore — a long leg resists
    more than a short one, so splitting a leg in two changes nothing;
  * "equal": every leg conducts alike whatever its length, the reading of the published studies.
"""

import math

import networkx as nx
import numpy as np

import karstnet as kn

CONFIDENCE = 0.95

# How many points of a curve are answered with: enough to draw it, however long the walks were.
MAX_CURVE_POINTS = 200


class NotPossible(Exception):
    """This network cannot be analysed this way; the text is one of a few fixed codes."""


def finite(value):
    if value is None:
        return None
    number = float(value)
    return number if math.isfinite(number) else None


def _fitted(value):
    """A fitted exponent. karstnet answers with none where the curve has too few points for a line.

    All three are nought or less only where the points run flat or the wrong way: a walker that gets
    no further with time, a network that boxes do not shrink. That is no dimension, however
    precisely the line was put through them.
    """
    number = finite(value)
    if number is None:
        raise NotPossible("too_few_points")
    if number <= 0:
        raise NotPossible("no_trend")
    return number


def _largest_piece(stations, legs):
    graph = nx.Graph()
    graph.add_edges_from((int(a), int(b)) for a, b in legs)
    pieces = sorted(nx.connected_components(graph), key=lambda piece: (-len(piece), min(piece)))
    # Rebuilt in the order of the station numbers: the seeded draws below go by a node's place in the
    # graph, and a set's own order is nobody's promise.
    piece = nx.Graph()
    piece.add_nodes_from((n, {"pos": np.asarray(stations[n], dtype=float)}) for n in sorted(pieces[0]))
    piece.add_edges_from(sorted((min(a, b), max(a, b)) for a, b in graph.subgraph(pieces[0]).edges()))
    return piece, {
        "stations": graph.number_of_nodes(),
        "stationsUsed": piece.number_of_nodes(),
        "legsUsed": piece.number_of_edges(),
        "pieces": len(pieces),
    }


def _conduct(graph, reading):
    for a, b, leg in graph.edges(data=True):
        length = float(np.linalg.norm(graph.nodes[a]["pos"] - graph.nodes[b]["pos"]))
        if reading == "length" and length <= 0:
            raise NotPossible("leg_without_length")
        leg["conductance"] = 1.0 / length if reading == "length" else 1.0


def _curve(xs, ys, fitted, parameters):
    """The points of a log-log plot and the line through the ones used, in base ten."""
    points = [{"x": finite(x), "y": finite(y)} for x, y in zip(xs, ys)]
    first, last = int(fitted[0]), int(fitted[1]) - 1
    if len(points) > MAX_CURVE_POINTS:
        # Evenly over a logarithmic axis, and always with the ends of the stretch the line was put through.
        spread = np.geomspace(1, len(points), MAX_CURVE_POINTS).round().astype(int) - 1
        kept = sorted({int(i) for i in spread} | {first, last})
        points = [points[i] for i in kept]
        first, last = kept.index(first), kept.index(last)
    return {
        "points": points,
        "fitFrom": first,
        "fitTo": last + 1,
        "slope": finite(parameters[0]) if parameters is not None else None,
        "intercept": finite(parameters[1]) if parameters is not None else None,
    }


def fractal_dimension(stations, legs, parameters):
    graph, coverage = _largest_piece(stations, legs)
    found = kn.tools.graph_fractal_dimension_with_memb(
        graph, r_values=np.arange(1, parameters["maxRadius"] + 1), confidence_level=CONFIDENCE,
        seed=parameters["seed"], verbose=0, make_plot=False)
    return {
        "value": _fitted(found["df"]),
        "low": finite(found["df"] - found["df_delta"]),
        "high": finite(found["df"] + found["df_delta"]),
        "confidence": CONFIDENCE,
        "curve": _curve(
            [found["G_mean_edge_length"], *found["G_red_mean_edge_length_list"]],
            [found["G_n_nodes"], *found["G_red_n_nodes_list"]],
            found["index_used_for_fit"], found["poly_fit_params"]),
        **coverage,
    }


def random_walk_dimension(stations, legs, parameters):
    graph, coverage = _largest_piece(stations, legs)
    found = kn.tools.graph_random_walk_dimension(
        graph, parameters["walks"], nsteps_max=parameters["maxSteps"],
        confidence_level=CONFIDENCE, seed=parameters["seed"], verbose=0, make_plot=False)
    distances = found["rw_square_dist_mean"]
    low, high = finite(found["drw_lim_min"]), finite(found["drw_lim_max"])
    if low is not None and high is not None and high < low:
        # The slope's interval reaches nought, where the dimension is without bound: only the lower end says anything.
        high = None
    return {
        "value": _fitted(found["drw"]),
        "low": low,
        "high": high,
        "confidence": CONFIDENCE,
        "curve": _curve(range(1, len(distances) + 1), distances, found["index_used_for_fit"], found["poly_fit_params"]),
        **coverage,
    }


def conductance_exponent(stations, legs, parameters):
    graph, coverage = _largest_piece(stations, legs)
    _conduct(graph, parameters["conductance"])
    found = kn.tools.graph_conductance_exponent(
        graph, parameters["pairs"], edge_weight="conductance", confidence_level=CONFIDENCE,
        seed=parameters["seed"], verbose=0, make_plot=False)
    return {
        "value": _fitted(found["dOmega"]),
        "low": finite(found["dOmega"] - found["dOmega_delta"]),
        "high": finite(found["dOmega"] + found["dOmega_delta"]),
        "confidence": CONFIDENCE,
        "curve": _curve(found["dist_mean"], found["weq_mean"], found["index_used_for_fit"], found["poly_fit_params"]),
        **coverage,
    }


def equivalent_conductance(stations, legs, parameters):
    """Between two stations: the flow that enters at the one and leaves at the other under a
    potential difference of one."""
    whole = nx.Graph()
    whole.add_edges_from((int(a), int(b)) for a, b in legs)
    start, end = parameters["from"], parameters["to"]
    if start not in whole or end not in whole or start == end:
        raise NotPossible("station_not_in_network")
    piece = nx.node_connected_component(whole, start)
    if end not in piece:
        raise NotPossible("stations_not_connected")
    graph = nx.Graph()
    graph.add_nodes_from((n, {"pos": np.asarray(stations[n], dtype=float)}) for n in sorted(piece))
    graph.add_edges_from(sorted((min(a, b), max(a, b)) for a, b in whole.subgraph(piece).edges()))
    _conduct(graph, parameters["conductance"])
    path = nx.shortest_path_length(
        graph, start, end, weight=lambda a, b, _: float(np.linalg.norm(graph.nodes[a]["pos"] - graph.nodes[b]["pos"])))
    used = {"stationsUsed": graph.number_of_nodes(), "legsUsed": graph.number_of_edges()}
    if graph.has_edge(start, end):
        # karstnet 2.0.2 solves the flow once for every piece the other stations fall into and adds the
        # results up, and counts a leg joining the two chosen stations again each time. The same leg as
        # two halves in a row, each conducting twice as well, is the same passage and is counted once.
        direct = graph.edges[start, end]["conductance"]
        graph.remove_edge(start, end)
        graph.add_edge(start, "middle", conductance=2 * direct)
        graph.add_edge("middle", end, conductance=2 * direct)
    _, entering = kn.tools.solve_flow_with_bc(
        graph, {start: 1.0, end: 0.0}, {n: 0.0 for n in graph if n not in (start, end)}, edge_weight="conductance")
    return {
        "value": finite(entering[start]),
        "shortestWayM": finite(path),
        "straightLineM": finite(np.linalg.norm(graph.nodes[start]["pos"] - graph.nodes[end]["pos"])),
        "stations": whole.number_of_nodes(),
        **used,
        "pieces": nx.number_connected_components(whole),
    }


ANALYSES = {
    "fractal-dimension": fractal_dimension,
    "random-walk-dimension": random_walk_dimension,
    "conductance-exponent": conductance_exponent,
    "equivalent-conductance": equivalent_conductance,
}
