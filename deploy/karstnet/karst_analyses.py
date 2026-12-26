# SPDX-License-Identifier: AGPL-3.0-or-later
"""The analyses somebody asks for of one survey's passage network, by karstnet.

Each takes the network and its parameters, already checked by the application, and answers with the
headline figure, the curve it was read off or the value of each leg or station, and what of the
network it covers. Those that measure a network's shape are defined for one connected network, so a
survey in several pieces is measured over its largest piece by stations, and the answer says how much
that left out.

Leg conductances, where an analysis needs them, are one of two readings:
  * "length": one over the leg's length, as if every passage had the same bore — a long leg resists
    more than a short one, so splitting a leg in two changes nothing;
  * "equal": every leg conducts alike whatever its length, the reading of the published studies.
"""

import heapq
import math
from collections import Counter

import networkx as nx
import numpy as np
from scipy.cluster.vq import ClusterError, kmeans2
from scipy.optimize import curve_fit
from scipy.sparse import coo_array
from scipy.sparse.csgraph import dijkstra
from scipy.spatial import cKDTree

import karstnet as kn

CONFIDENCE = 0.95

# How many points of a curve are answered with: enough to draw it, however long the walks were.
MAX_CURVE_POINTS = 200

# A leg carrying less than this share of the flow carries none: a dead end answers with rounding.
CARRIES = 1e-9

# How many times the stations are grouped, each from other starting points; the closest grouping is kept.
SECTOR_STARTS = 8

# How often one grouping is improved. Fixed, so a long cave costs what the estimate says.
SECTOR_ROUNDS = 100

# The most suggestions of one sort that are answered with; the counts are always of all of them.
MAX_SUGGESTIONS = 500

# How many times longer than the gap the way round has to be.
LOOP_DETOUR = 10

# Fewer measured sizes than this say nothing dependable about how size changes along a cave.
MIN_SIZES = 30

# How many measured stations an estimate is made from: the nearest ones along the passages.
SIZE_NEIGHBOURS = 12

# The share of the measured sizes that lie in the range their own estimate would have been given.
SIZE_COVERAGE = 0.8

# From how many stations the change of size with distance is looked at, and in how many steps.
VARIOGRAM_STARTS = 300

# How many pairs of stations are looked at for that, about.
MAX_VARIOGRAM_PAIRS = 4_000_000
VARIOGRAM_STEPS = 15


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


def _length(graph, a, b):
    return float(np.linalg.norm(graph.nodes[a]["pos"] - graph.nodes[b]["pos"]))


def _conduct(graph, reading):
    for a, b, leg in graph.edges(data=True):
        length = _length(graph, a, b)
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


def _between(stations, legs, parameters):
    """The piece holding the two chosen stations, each leg with its conductance, and the flow that a
    potential difference of one sends through it: the network, the potentials, the total."""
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
    solved = graph
    if graph.has_edge(start, end):
        # karstnet 2.0.2 solves the flow once for every piece the other stations fall into and adds the
        # results up, and counts a leg joining the two chosen stations again each time. The same leg as
        # two halves in a row, each conducting twice as well, is the same passage and is counted once.
        solved = graph.copy()
        direct = graph.edges[start, end]["conductance"]
        solved.remove_edge(start, end)
        solved.add_edge(start, "middle", conductance=2 * direct)
        solved.add_edge("middle", end, conductance=2 * direct)
    potentials, entering = kn.tools.solve_flow_with_bc(
        solved, {start: 1.0, end: 0.0}, {n: 0.0 for n in solved if n not in (start, end)}, edge_weight="conductance")
    path = nx.shortest_path_length(graph, start, end, weight=lambda a, b, _: _length(graph, a, b))
    return graph, potentials, float(entering[start]), {
        "shortestWayM": finite(path),
        "straightLineM": finite(_length(graph, start, end)),
        "stations": whole.number_of_nodes(),
        "stationsUsed": graph.number_of_nodes(),
        "legsUsed": graph.number_of_edges(),
        "pieces": nx.number_connected_components(whole),
    }


def equivalent_conductance(stations, legs, parameters):
    """Between two stations: the flow that enters at the one and leaves at the other under a
    potential difference of one."""
    _, _, total, about = _between(stations, legs, parameters)
    return {"value": finite(total), **about}


def flow(stations, legs, parameters):
    """The same flow, leg by leg: what share of it each leg carries."""
    graph, potentials, total, about = _between(stations, legs, parameters)
    edges = list(graph.edges())
    shares = [
        # Rounding can leave a leg that carries everything a hair above the whole.
        min(1.0, abs(graph.edges[a, b]["conductance"] * (potentials[a] - potentials[b])) / total) for a, b in edges]
    carrying = [bool(share > CARRIES) for share in shares]
    return {
        "value": finite(total),
        **about,
        "legsCarrying": sum(carrying),
        "carryingM": finite(sum(_length(graph, a, b) for (a, b), carries in zip(edges, carrying) if carries)),
        "elements": {
            "legs": [[a, b] for a, b in edges],
            "legValues": [finite(share) if carries else 0.0 for share, carries in zip(shares, carrying)],
        },
    }


def _grouped(points, wanted, seed):
    """The k-means grouping of the points, the closest of several.

    Not karstnet's own: it starts from points drawn blindly and gives up when a group empties or when
    it has not settled in a hundred rounds, which on a long unbranched cave is most of the time, after
    minutes. This is the same grouping from starting points spread over the network.
    """
    best, closest = None, math.inf
    for start in range(SECTOR_STARTS):
        try:
            centres, group = kmeans2(points, wanted, iter=SECTOR_ROUNDS, minit="++", missing="raise", seed=seed + start)
        except ClusterError:
            continue
        spread = float(((points - centres[group]) ** 2).sum())
        if len(np.unique(group)) == wanted and spread < closest:
            best, closest = group, spread
    if best is None:
        raise NotPossible("no_sectors")
    return best


def sectors(stations, legs, parameters):
    """Parts of the network that hang together more closely within than between them."""
    graph, coverage = _largest_piece(stations, legs)
    wanted = parameters["sectors"]
    if graph.number_of_nodes() <= wanted:
        raise NotPossible("too_few_stations")
    _conduct(graph, parameters["conductance"])
    dimensions = min(wanted, graph.number_of_nodes() - 1)
    # Solved around a value just below nought, where the smallest ones lie: asked for them directly the
    # solver takes minutes on a long cave. The start is fixed, or the answer would differ from run to run.
    scale = float(np.mean([leg["conductance"] for _, _, leg in graph.edges(data=True)]))
    values, vectors = kn.tools.laplacian_eigs(
        graph, edge_weight="conductance", k=dimensions + 1, sigma=-1e-6 * scale, which="LM",
        v0=np.random.default_rng(0).random(graph.number_of_nodes()))
    order = np.argsort(values)
    values, vectors = values[order], vectors[:, order]
    if not values[1] > 0:
        raise NotPossible("no_sectors")
    group = _grouped(vectors[:, 1:dimensions + 1] / np.sqrt(values[1:dimensions + 1]), wanted, parameters["seed"])
    # A group can be near in this sense and still not hang together: each of its pieces is a sector then.
    sector = {}
    for g in range(wanted):
        for piece in nx.connected_components(graph.subgraph(n for n, of in zip(graph, group) if of == g)):
            sector.update(dict.fromkeys(piece, min(piece)))
    # Numbered by size, so that the first is the largest whatever the draw called it.
    sizes = Counter(sector.values())
    number = {old: i for i, old in enumerate(sorted(sizes, key=lambda s: (-sizes[s], s)))}
    parts = [{"stations": sizes[old], "lengthM": 0.0} for old in sorted(number, key=number.get)]
    joints, between = 0, 0.0
    for a, b in graph.edges():
        if sector[a] == sector[b]:
            parts[number[sector[a]]]["lengthM"] += _length(graph, a, b)
        else:
            joints += 1
            between += _length(graph, a, b)
    nodes = list(graph)
    return {
        "value": len(parts),
        **coverage,
        "sectors": parts,
        "joiningLegs": joints,
        "joiningM": finite(between),
        "elements": {
            "stations": nodes,
            "stationValues": [number[sector[n]] for n in nodes],
            "legs": [[a, b] for a, b in graph.edges()],
        },
    }


def _measured_sizes(stations, legs, parameters):
    """The whole network, what karstnet measured at its stations, those of them that are no junction,
    and those with both a width and a height."""
    whole = nx.Graph()
    whole.add_nodes_from((n, {"pos": np.asarray(p, dtype=float)}) for n, p in enumerate(stations))
    whole.add_edges_from((int(a), int(b)) for a, b in legs)
    shots = {}
    for station, dx, dy, dz in parameters.get("wallShots", []):
        shots.setdefault(int(station), []).append(whole.nodes[int(station)]["pos"] + np.array([dx, dy, dz], dtype=float))
    if not shots:
        raise NotPossible("no_wall_shots")
    nx.set_node_attributes(whole, shots, "splays")
    found = kn.geom.calc_conduit_dimensions(whole, output="csdim", update_graph=False, verbose=0)
    # At a junction there is no one direction to measure across, and karstnet answers with twice the
    # mean length of the shots for both. That is no width and no height: shown, and kept out of the summary.
    measured = [n for n in sorted(found) if whole.degree[n] <= 2]
    both = [n for n in measured if found[n][0] > 0 and found[n][1] > 0]
    if not both:
        raise NotPossible("no_measurable_station")
    return whole, shots, found, measured, both


def passage_size(stations, legs, parameters):
    """Width and height at each station, from the shots its surveyor fired at the walls."""
    whole, shots, found, measured, both = _measured_sizes(stations, legs, parameters)
    nodes = sorted(found)
    return {
        "value": finite(np.median([found[n][0] for n in both])),
        "medianHeightM": finite(np.median([found[n][1] for n in both])),
        "stations": sum(1 for n in whole if whole.degree[n] > 0),
        "stationsUsed": len(both),
        "legsUsed": whole.number_of_edges(),
        "pieces": nx.number_connected_components(whole.subgraph(n for n in whole if whole.degree[n] > 0)),
        "junctions": len(found) - len(measured),
        # On a shaft there is no level direction to measure a width across, and shots to one side only
        # leave the other unknown.
        "unmeasured": len(shots) - (len(found) - len(measured)) - len(both),
        "elements": {
            "stations": nodes,
            "widthsM": [finite(found[n][0]) for n in nodes],
            "heightsM": [finite(found[n][1]) for n in nodes],
            "junction": [bool(whole.degree[n] > 2) for n in nodes],
            "legs": [[a, b] for a, b in whole.edges()],
        },
    }


def _nearest_known(graph, known, count):
    """For every station the nearest known ones along the passages, itself left out, as (distance, station)."""
    nearest = {n: {} for n in graph}
    queue = [(0.0, n, n) for n in sorted(known)]
    heapq.heapify(queue)
    while queue:
        distance, n, source = heapq.heappop(queue)
        # One more than asked for, since a known station is the first of its own.
        if source in nearest[n] or len(nearest[n]) > count:
            continue
        nearest[n][source] = distance
        for other, leg in graph[n].items():
            if source not in nearest[other] and len(nearest[other]) <= count:
                heapq.heappush(queue, (distance + leg["length"], other, source))
    return {n: [(d, k) for k, d in found.items() if k != n][:count] for n, found in nearest.items()}


def _distances_between(graph, pairs):
    """How far apart along the passages the stations of each pair are; each pair comes with a length it cannot exceed."""
    at = {n: i for i, n in enumerate(graph)}
    ends = np.array([(at[a], at[b]) for a, b in graph.edges()])
    lengths = np.array([leg["length"] for _, _, leg in graph.edges(data=True)])
    ways = coo_array((lengths, (ends[:, 0], ends[:, 1])), shape=(len(at), len(at))).tocsr()
    wanted = {}
    for (a, b), limit in pairs.items():
        wanted.setdefault(a, []).append((b, limit))
    sources, found = sorted(wanted), {}
    for first in range(0, len(sources), 128):
        some = sources[first:first + 128]
        limit = max(limit for a in some for _, limit in wanted[a])
        distances = dijkstra(ways, directed=False, indices=[at[a] for a in some], limit=limit * (1 + 1e-9) + 1e-6)
        for row, a in zip(distances, some):
            for b, _ in wanted[a]:
                found[a, b] = float(row[at[b]])
    return found


def _apart(graph, known, seed):
    """Pairs of measured stations as (distance along the passages, the one, the other), the last two as
    places in `known`, and how far apart the furthest pairs looked at are.

    karstnet gathers the same pairs one by one, for each size anew, which on a long cave is more than the
    worker's memory holds.
    """
    at = {n: i for i, n in enumerate(graph)}
    ends = np.array([(at[a], at[b]) for a, b in graph.edges()])
    lengths = np.array([leg["length"] for _, _, leg in graph.edges(data=True)])
    ways = coo_array((lengths, (ends[:, 0], ends[:, 1])), shape=(len(at), len(at))).tocsr()
    places = np.array([at[n] for n in known])
    # A third of the longest way from the first measured station of the piece with most of them: beyond
    # that few pairs are left, all of them between the same two ends of the cave.
    measured = set(known)
    piece = max(nx.connected_components(graph), key=lambda piece: (len(piece & measured), -min(piece)))
    first = min(piece & measured)
    longest = max(nx.single_source_dijkstra_path_length(graph, first, weight="length").values()) / 3
    # Fewer starts where each finds more: the steps are full long before the last of them.
    count = min(VARIOGRAM_STARTS, max(30, MAX_VARIOGRAM_PAIRS // len(known)), len(known))
    starts = np.sort(np.random.default_rng(seed).choice(len(known), count, replace=False))
    found = []
    for i in range(0, count, 32):
        some = starts[i:i + 32]
        distances = dijkstra(ways, directed=False, indices=places[some], limit=longest)[:, places]
        row, other = np.nonzero(np.isfinite(distances))
        there = some[row] != other
        row, other = row[there], other[there]
        found.append((distances[row, other], some[row], other))
    return [np.concatenate(part) for part in zip(*found)], longest


def _variogram(values, pairs, longest):
    """How much the values of two stations differ with the way between them: karstnet's experimental
    variogram, and the exponential curve through it as (nugget, sill, range)."""
    # Equal sizes have logarithms that differ by rounding only.
    if np.ptp(values) < 1e-9:
        raise NotPossible("same_size_everywhere")
    apart, one, other = pairs
    if not len(apart):
        raise NotPossible("sizes_too_scattered")
    with np.errstate(invalid="ignore", divide="ignore"):
        distance, difference, count = kn.tools.variogram_exp_from_variogram_cloud(
            (apart, 0.5 * (values[one] - values[other]) ** 2, len(apart)), ncla=VARIOGRAM_STEPS, make_plot=False)
    kept = count >= 10
    if kept.sum() < 4:
        raise NotPossible("sizes_too_scattered")
    distance, difference, count = distance[kept], difference[kept], count[kept]
    variance = float(np.var(values))
    # An exponential, because along passages that branch it is always a possible covariance; the usual
    # spherical one is not.
    (nugget, sill, reach), _ = curve_fit(
        lambda h, n, s, r: n + s * (1 - np.exp(-3 * h / r)), distance, difference,
        p0=(0.2 * variance, 0.8 * variance, longest / 3), sigma=1 / np.sqrt(count),
        bounds=([0.0, 1e-6 * variance, longest * 1e-3], [2 * variance, 4 * variance, longest * 10]), max_nfev=5000)
    # Two stations at one place never agree wholly, and without that the sums below could not be solved.
    nugget = max(float(nugget), 1e-3 * variance)
    return (nugget, float(sill), float(reach)), [
        {"x": finite(x), "y": finite(y)} for x, y in zip(distance, difference)]


def _krige(values, model, nearest, between):
    """Ordinary kriging of each station from its own nearest known ones: {station: (estimate, deviation)}."""
    nugget, sill, reach = model
    estimates, alike = {}, {}
    for n, known in nearest.items():
        if known:
            alike.setdefault(len(known), []).append(n)
    for count, nodes in alike.items():
        for first in range(0, len(nodes), 4096):
            some = nodes[first:first + 4096]
            left = np.zeros((len(some), count + 1, count + 1))
            right = np.ones((len(some), count + 1))
            known = np.empty((len(some), count))
            left[:, :count, count] = left[:, count, :count] = 1.0
            for i, n in enumerate(some):
                sources = [k for _, k in nearest[n]]
                known[i] = [values[k] for k in sources]
                right[i, :count] = [d for d, _ in nearest[n]]
                for a in range(count):
                    for b in range(a + 1, count):
                        x, y = sources[a], sources[b]
                        left[i, a, b] = left[i, b, a] = between[(x, y) if x < y else (y, x)]
            block = np.s_[:, :count, :count]
            left[block] = sill * np.exp(-3 * left[block] / reach)
            left[:, range(count), range(count)] = sill + nugget
            right[:, :count] = sill * np.exp(-3 * right[:, :count] / reach)
            weights = np.linalg.solve(left, right[:, :, None])[:, :, 0]
            estimate = (weights[:, :count] * known).sum(axis=1)
            # Never surer than two measurements at one place: around loops the sum can fall below that, and
            # nought would read as certain.
            variance = np.maximum(sill + nugget - (weights * right).sum(axis=1), nugget)
            for n, e, v in zip(some, estimate, variance):
                estimates[n] = (float(e), math.sqrt(v))
    return estimates


def passage_size_estimate(stations, legs, parameters):
    """What the passages may measure where nobody measured them, from how size changes along the cave.

    Estimates, each with the range it may lie in, and only for stations without a measured size. They
    are made of the logarithms, so that none is below nought and a range is so many times more or less.
    """
    whole, _, found, _, both = _measured_sizes(stations, legs, parameters)
    whole.remove_nodes_from([n for n in whole if whole.degree[n] == 0])
    both = [n for n in both if n in whole]
    if len(both) < MIN_SIZES:
        raise NotPossible("too_few_sizes")
    if len(both) == whole.number_of_nodes():
        raise NotPossible("nothing_to_estimate")
    for a, b, leg in whole.edges(data=True):
        # A leg of no length still joins its stations; a nought would be read as no leg.
        leg["length"] = max(_length(whole, a, b), 1e-9)
    nearest = _nearest_known(whole, both, SIZE_NEIGHBOURS)
    pairs = {}
    for known in nearest.values():
        for i, (d, a) in enumerate(known):
            for e, b in known[i + 1:]:
                pair = (a, b) if a < b else (b, a)
                pairs[pair] = min(pairs.get(pair, math.inf), d + e)
    between = _distances_between(whole, pairs)

    measured = set(both)
    without = [n for n in sorted(whole) if n not in measured]
    pairs, longest = _apart(whole, both, parameters["seed"])
    figures, ranges = {}, {}
    for which, name in enumerate(("width", "height")):
        values = {n: math.log(found[n][which]) for n in both}
        model, points = _variogram(np.array([values[n] for n in both]), pairs, longest)
        estimates = _krige(values, model, nearest, between)
        # Each measured station was estimated from the others only, which says how far off an estimate is.
        # The ranges are as wide as it takes for the measured ones to lie in theirs that often.
        checked = [n for n in both if n in estimates]
        if len(checked) < MIN_SIZES:
            raise NotPossible("sizes_too_scattered")
        off = np.array([abs(values[n] - estimates[n][0]) for n in checked])
        widen = float(np.quantile(off / np.array([estimates[n][1] for n in checked]), SIZE_COVERAGE, method="higher"))
        middle = float(np.median([values[n] for n in both]))
        figures[name] = {
            "typicalErrorPercent": finite(100 * (math.exp(float(np.median(off))) - 1)),
            # The same question answered with the cave's middle size everywhere: an estimate no nearer than
            # that knows nothing about the place.
            "plainErrorPercent": finite(100 * (math.exp(float(np.median([abs(values[n] - middle) for n in checked]))) - 1)),
            "variogram": {"points": points, "nugget": model[0], "sill": model[1], "rangeM": model[2]},
        }
        ranges[name] = {
            n: [finite(math.exp(e)), finite(math.exp(e - widen * s)), finite(math.exp(e + widen * s))]
            for n in without if n in estimates for e, s in [estimates[n]]}
    nodes = [n for n in without if n in ranges["width"]]
    if not nodes:
        # Every piece that lacks sizes lacks them wholly.
        raise NotPossible("nothing_to_estimate")
    return {
        "value": finite(np.median([ranges["width"][n][0] for n in nodes])),
        "medianHeightM": finite(np.median([ranges["height"][n][0] for n in nodes])),
        "stations": whole.number_of_nodes(),
        "stationsUsed": len(both),
        "legsUsed": whole.number_of_edges(),
        "pieces": nx.number_connected_components(whole),
        "estimated": len(nodes),
        "outOfReach": len(without) - len(nodes),
        "coverage": SIZE_COVERAGE,
        "widthEstimate": figures["width"],
        "heightEstimate": figures["height"],
        "elements": {
            "stations": nodes,
            "widthsM": [ranges["width"][n][0] for n in nodes],
            "heightsM": [ranges["height"][n][0] for n in nodes],
            "widthRangesM": [ranges["width"][n][1:] for n in nodes],
            "heightRangesM": [ranges["height"][n][1:] for n in nodes],
            "legs": [[a, b] for a, b in whole.edges()],
        },
    }


def clean_up(stations, legs, parameters):
    """Places worth a second look: likely wall shots recorded as passage, and joints that may be missing."""
    graph = nx.Graph()
    graph.add_edges_from((int(a), int(b)) for a, b in legs)
    nx.set_node_attributes(graph, {n: [str(n)] for n in graph}, "fulladdress")
    within = float(parameters["joinWithinM"])
    stars = {int(n): sorted(int(e) for e in ends) for n, ends in kn.clean.find_splays_via_structure(graph).items()}

    nodes = sorted(graph)
    place = np.array([stations[n] for n in nodes], dtype=float)
    pieces = sorted(nx.connected_components(graph), key=lambda piece: (-len(piece), min(piece)))
    piece_of = {n: i for i, piece in enumerate(pieces) for n in piece}
    # karstnet's own search compares every two stations one by one, minutes on a large cave; through a
    # tree the nearest pair is the same one. Each piece looks only at the stations of the later, smaller
    # ones that lie in the box around it, so nothing here grows with the pairs of near stations.
    at = {n: i for i, n in enumerate(nodes)}
    label = np.array([piece_of[n] for n in nodes])
    joints = []
    for i, piece in enumerate(pieces[:-1]):
        members = sorted(piece)
        own = place[[at[n] for n in members]]
        near = np.flatnonzero(
            (label > i) & np.all((place >= own.min(axis=0) - within) & (place <= own.max(axis=0) + within), axis=1))
        if not len(near):
            continue
        distances, found = cKDTree(own).query(place[near], distance_upper_bound=within)
        nearest = {}
        for k in np.flatnonzero(distances < within):
            j = int(label[near[k]])
            if j not in nearest or distances[k] < nearest[j][0]:
                nearest[j] = (float(distances[k]), members[int(found[k])], nodes[int(near[k])])
        joints.extend(nearest.values())

    # A dead end close to a place it is a long way round from. karstnet's search takes the one nearest
    # station and leaves out a fixed number of legs around the end, so the side passage's own stations
    # hide the far one; here the way round decides, whatever length the legs have.
    ends = np.array([(at[a], at[b]) for a, b in graph.edges()])
    # A leg of no length still joins its stations; a nought would be read as no leg.
    lengths = np.maximum(np.linalg.norm(place[ends[:, 0]] - place[ends[:, 1]], axis=1), 1e-9)
    ways = coo_array((lengths, (ends[:, 0], ends[:, 1])), shape=(len(nodes), len(nodes))).tocsr()
    everything = cKDTree(place)
    likely = {e for found in stars.values() for e in found}
    is_likely = np.array([n in likely for n in nodes])
    loops = {}
    for a, n in enumerate(nodes):
        if graph.degree[n] != 1 or is_likely[a]:
            continue
        hits = np.array(everything.query_ball_point(place[a], within))
        hits = hits[(hits != a) & ~is_likely[hits] & (label[hits] == label[a])]
        distances = np.linalg.norm(place[hits] - place[a], axis=1)
        order = np.lexsort((hits, distances))
        hits, distances = hits[order], distances[order]
        # The nearest that qualifies is wanted, so the near ones are asked about first: how far round
        # they are takes a search of ten times their distance only.
        reach, done = within / 8, 0
        while done < len(hits):
            upto = int(np.searchsorted(distances, reach, side="right"))
            if upto > done:
                far = LOOP_DETOUR * distances[done:upto]
                round_about = dijkstra(ways, directed=False, indices=a, limit=float(far[-1]))[hits[done:upto]]
                there = np.flatnonzero((round_about > far) & (distances[done:upto] < within))
                if len(there):
                    k = done + int(there[0])
                    b = nodes[int(hits[k])]
                    loops[min(n, b), max(n, b)] = float(distances[k])
                    break
                done = upto
            reach = min(2 * reach, within) if reach < within else math.inf
    loops = [(distance, a, b) for (a, b), distance in loops.items()]

    joints.sort()
    loops.sort()
    shots = sum(len(found) for found in stars.values())
    return {
        "value": shots + len(joints) + len(loops),
        "stations": graph.number_of_nodes(),
        "stationsUsed": graph.number_of_nodes(),
        "legsUsed": graph.number_of_edges(),
        "pieces": len(pieces),
        "likelyWallShots": shots,
        "missingJoints": len(joints),
        "possibleLoops": len(loops),
        "elements": {
            "wallShots": [[n, e] for n, found in sorted(stars.items()) for e in found][:MAX_SUGGESTIONS],
            "joints": [{"from": a, "to": b, "distanceM": round(d, 2)} for d, a, b in joints[:MAX_SUGGESTIONS]],
            "loops": [{"from": a, "to": b, "distanceM": round(d, 2)} for d, a, b in loops[:MAX_SUGGESTIONS]],
        },
    }


ANALYSES = {
    "fractal-dimension": fractal_dimension,
    "random-walk-dimension": random_walk_dimension,
    "conductance-exponent": conductance_exponent,
    "equivalent-conductance": equivalent_conductance,
    "flow": flow,
    "sectors": sectors,
    "passage-size": passage_size,
    "passage-size-estimate": passage_size_estimate,
    "clean-up": clean_up,
}
