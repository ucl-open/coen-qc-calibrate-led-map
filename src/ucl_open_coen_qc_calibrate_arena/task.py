# Import core types
from typing import Literal
from pydantic import Field

from swc.aeon.io import reader
from swc.aeon.schema import BaseSchema, data_reader

from ucl_open_coen_qc_calibrate_arena import __semver__

# TODO - should inherit from some TaskParameters base class rather than BaseSchema
class UclOpenCoenQcCalibrateArenaTaskParameters(BaseSchema):
    ...


class UclOpenCoenQcCalibrateArenaTaskLogic(BaseSchema):
    version: Literal[__semver__] = __semver__
    name: Literal["UclOpenCoenQcCalibrateArena"] = Field(default="UclOpenCoenQcCalibrateArena", description="Name of the task logic", frozen=True)
    task_parameters: UclOpenCoenQcCalibrateArenaTaskParameters = Field(description="Parameters of the task logic")
    ...