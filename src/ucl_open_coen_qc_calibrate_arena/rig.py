from typing import Literal, Dict
from pydantic import Field

from coen_rigs.core.rig import Rig

from ucl_open_coen_qc_calibrate_arena import __semver__


class UclOpenCoenQcCalibrateArenaRig(Rig):
    version: Literal[__semver__] = __semver__
    ...