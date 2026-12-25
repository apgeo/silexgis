"""Turn the reference networks that may not be committed into node/link files and goldens.

Run inside the pinned container by karstnet-oracle.mjs --local; never on a request path.

karstnet 2.0 ships three more published cave surveys beside the two committed under the
test fixtures. Their licence (CC BY-NC-SA 4.0) does not fit this repository, so they are
read here, on the developer's machine, from a checkout of the reference implementation,
and nothing of them is ever written into the working tree. Each is loaded with the
reference implementation's own reader for its format, written out as the same pair of
_nodes.dat / _links.dat files the committed networks use, and then measured by oracle.py
from those files, so the .NET suite and the reference read exactly the same graph.

Only counts are printed: the networks are real caves, and what this script reads stays in
the output directory it was given.
"""

import contextlib
import io
import os
import sys

import networkx as nx

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import karstnet as kn  # noqa: E402
import oracle  # noqa: E402

# Name written out, the reader, and the file under the checkout's docs/source/data folder.
# Seefeldhöhle is read from the graph file the reference's own notebooks read it from; its
# shapefile export drops the third coordinate, and a network with no heights would leave the
# 3D figures untested.
NETWORKS = [
    ("Migovec", "therion", "Migovec.sql"),
    ("ReveEveille", "therion", "ReveEveille.sql"),
    ("Seefeldhoele", "yaml", os.path.join("047_Seefeldhoele_000", "047_Seefeldhoele_000.yaml")),
]


def _read(kind, path):
    # The readers print as they go, and what they print can quote the survey.
    with contextlib.redirect_stdout(io.StringIO()):
        if kind == "therion":
            return kn.io_func.networkx_from_therion_sql(
                path, remove_flagged_edges=True, verbose=False)
        return kn.io_func.networkx_from_yaml(path)


def _write(graph, basename):
    """Writes the graph as the committed networks are written: one XYZ row per station, and
    the edge list over those row numbers counted from one."""
    nodes = sorted(graph.nodes())
    row = {node: index + 1 for index, node in enumerate(nodes)}
    flat = 0
    with open(basename + "_nodes.dat", "w", encoding="utf-8", newline="\n") as handle:
        for node in nodes:
            pos = list(graph.nodes[node]["pos"])
            if len(pos) < 3:
                pos = pos + [0.0]
                flat += 1
            handle.write("%r %r %r\n" % (float(pos[0]), float(pos[1]), float(pos[2])))
    edges = 0
    with open(basename + "_links.dat", "w", encoding="utf-8", newline="\n") as handle:
        for u, v in graph.edges():
            if u == v:
                continue
            handle.write("%d %d\n" % (row[u], row[v]))
            edges += 1
    return len(nodes), edges, flat


def main(argv):
    source, work = argv[1], argv[2]
    names = []
    for name, kind, relative in NETWORKS:
        graph = _read(kind, os.path.join(source, relative))
        graph = nx.Graph(graph)
        graph.remove_nodes_from([n for n in graph.nodes() if "pos" not in graph.nodes[n]])
        nodes, edges, flat = _write(graph, os.path.join(work, name))
        print("%s: %d stations, %d shots written%s" % (
            name, nodes, edges, "" if flat == 0 else ", %d without a height" % flat))
        names.append(name)

    with contextlib.redirect_stdout(io.StringIO()):
        status = oracle.main(["oracle.py", work] + names)
    return status


if __name__ == "__main__":
    sys.exit(main(sys.argv))
