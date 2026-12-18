"""src\\main.bonsai (the LED sweep) against the lab's rules for a workflow's hardware (coen_rigs.rigs.workflow_lint): the
arena's rig list, never a device opened by hand, and the raw file app-rig-control reads."""

from pathlib import Path

import pytest
from coen_rigs.rigs import workflow_lint as lint

ROOT = Path(__file__).parents[1]
W, XSI = lint.W, lint.XSI
LAUNCH = {"ConfigRoot", "SubjectId", "SessionId", "LaunchId"}


@pytest.fixture(scope="module")
def wf():
    return lint.Workflow(ROOT, "main.bonsai")


def test_every_workflow_in_src_is_checked():
    # scripts\check-workflow.ps1 checks every src\*.bonsai; these tests name each one.
    assert sorted(p.name for p in (ROOT / "src").glob("*.bonsai")) == ["main.bonsai"]


def test_the_hardware_is_the_arena_rig_list(wf):
    # Ready also waits for the workflow's own stage: the first camera image measured after the arena's entry is read.
    assert lint.hardware_problems(wf) == []
    assert dict(lint.hardware(wf))[lint.READY_GATE]["WorkflowStages"] == "CalibrationReady"


def test_the_devices_it_drives(wf):
    devices = lint.required_devices(wf)
    assert ("LedArena-Main", "ledArena") in devices and ("Camera-Overhead", "camera") in devices


def test_no_device_opened_by_hand(wf):
    assert lint.hand_opened_devices(wf) == []


def test_no_shared_mapping(wf):
    assert lint.shared_mapping_problems(wf.root) == []


def test_every_announcer_never_completes(wf):
    assert lint.ready_announcer_problems(wf.root) == []


def test_every_command_is_declared(wf):
    assert lint.undeclared_commands(wf) == [] and lint.declared_twice(wf) == []


def test_no_experiment_folder(wf):
    assert lint.no_experiment_folder_problems(wf) == []


def test_no_launch_property_but_the_lab_ones(wf):
    top = lint.nodes_and_edges(lint.child(wf.root, W + "Workflow"))[0]
    names = {p.get("DisplayName") or p.get("Name") for n in top if n.get(XSI) == "ExternalizedMapping" for p in n.iter(W + "Property")}
    assert names == LAUNCH


def test_the_sweep_file_keeps_its_columns(wf):
    # app-rig-control's led_map reads these columns, led -1 for a dark frame, brightness and threshold the same on every row.
    assert ("new(Row.Led as led, Row.Blobs as blobs, Row.Pixels as pixels, Row.Peak as peak, Row.X as x, Row.Y as y, "
            "Row.SecondPixels as secondPixels, Row.Width as width, Row.Height as height, "
            "Row.Brightness as brightness, Row.Threshold as threshold)") in wf.text
    assert "{0}\\calibration\\LedArena-Main-Sweep.csv" in wf.text


def test_the_brightness_search_has_its_own_file(wf):
    # One row per probe measured, replaced each run like the sweep's.
    assert ("new(SearchRow.Brightness as brightness, SearchRow.Led as led, SearchRow.Blobs as blobs, SearchRow.Pixels as pixels, "
            "SearchRow.Peak as peak, SearchRow.DarkLevel as darkLevel)") in wf.text
    assert "{0}\\calibration\\LedArena-Main-Brightness.csv" in wf.text
    assert wf.text.count("orl:CsvWriter") == 2 and wf.text.count("<io:Overwrite>true</io:Overwrite>") == 2


def test_the_sweep_drives_the_arena_and_reports(wf):
    # Its frames go to the arena's commands; the led metric is the page's prompt, points and Finished end the run.
    assert "<Name>LedArena-Main.Commands</Name>" in wf.text and 'xsi:type="p1:LedSweep"' in wf.text
    assert "<orcl:Name>led</orcl:Name>" in wf.text and "<orcl:Name>points</orcl:Name>" in wf.text
    assert "<orcl:Phase>Finished</orcl:Phase>" in wf.text


def test_live_view_is_last_and_fed_by_nothing(wf):
    assert lint.live_view_problems(wf) == []


def test_the_launch_id_reaches_the_controller(wf):
    assert lint.launch_id_problems(wf) == []


def test_read_lab_rig_and_no_experiment_folder_are_top_level(wf):
    nodes, edges = lint.nodes_and_edges(lint.child(wf.root, W + "Workflow"))
    assert [n.get("Path") for n in nodes[1:3]] == [lint.READ_LAB_RIG, lint.NO_EXPERIMENT_FOLDER]
    assert [p.get("Name") for p in nodes[0].iter(W + "Property")] == ["ConfigRoot"] and (0, 1) in [e[:2] for e in edges]


def test_a_stop_ends_headless_bonsai(wf):
    assert wf.text.count("orcl:EndAfterStop") == 1
