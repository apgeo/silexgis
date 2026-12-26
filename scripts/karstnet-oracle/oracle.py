"""Compute the reference topology metrics for the committed karst networks.

Run inside the pinned container by karstnet-oracle.mjs; not importable by the server and
never on a request path. It reads a <name>_nodes.dat / <name>_links.dat pair, hands it to
the reference implementation, and writes one JSON document per network. Those documents
are committed, and the .NET suite asserts against them without needing Python installed.

The figures themselves are computed by karst_figures.py, which the karstnet worker runs too: it
says what each one is and how the reference reads the published method.
"""

import json
import os
import sys

import karstnet as kn

import karst_figures


def measure(basename):
    raised = []
    result = {"network": basename, **karst_figures.figures(kn.from_nodlink_dat(basename), raised)}
    # A reference value may be null because the reference says so, never because it broke.
    if raised:
        raise SystemExit(f"{basename}: the reference could not compute {raised}")
    return result


def main(argv):
    if len(argv) < 3:
        print("usage: oracle.py <fixture-dir> <network> [<network> ...]", file=sys.stderr)
        return 2

    fixture_dir = argv[1]
    os.chdir(fixture_dir)

    for network in argv[2:]:
        result = measure(network)
        out = network.lower() + ".golden.json"
        with open(out, "w", encoding="utf-8", newline="\n") as handle:
            json.dump(result, handle, indent=2, sort_keys=False)
            handle.write("\n")
        print("wrote " + out)

    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
