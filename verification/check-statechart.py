#!/usr/bin/env python3
"""Fails if the state chart and the TLA+ model describe different actions.

The model's actions are the ones listed in `Next` in tla/NoteFlow.tla. The chart names the action each arrow
stands for in a `%% tla: <Action>` line. Every model action must appear in the chart, and every action named
in the chart must exist in the model, so neither can change without the other.
"""
import pathlib
import re
import sys

here = pathlib.Path(__file__).parent
spec = (here / "tla" / "NoteFlow.tla").read_text()
chart = (here / "STATECHART.md").read_text()

block = re.search(r"^Next ==\n(.*?)\n\n", spec, re.S | re.M)
if not block:
    sys.exit("Could not find the Next definition in NoteFlow.tla")
model_actions = set(re.findall(r"\b([A-Z][A-Za-z]+)\(n\)", block.group(1)))
chart_actions = set(re.findall(r"%% tla: ([A-Za-z]+)", chart))
if not model_actions or not chart_actions:
    sys.exit("Found no actions in the model or the state chart: the patterns no longer match, so nothing was compared")

missing_in_chart = model_actions - chart_actions
unknown_in_model = chart_actions - model_actions
for name in sorted(missing_in_chart):
    print(f"The model has action {name} but the state chart does not show it.")
for name in sorted(unknown_in_model):
    print(f"The state chart names {name} but the model has no such action.")
if missing_in_chart or unknown_in_model:
    sys.exit(1)
print(f"State chart and model agree on {len(model_actions)} actions: {', '.join(sorted(model_actions))}")
