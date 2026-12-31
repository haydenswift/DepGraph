import asyncio
import logging
import os
from pathlib import Path
import re

from pydantic import BaseModel

_PACKAGE_ID = re.compile(r"[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}\Z")
_FRAMEWORK = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}\Z")
_PROJECT_SUFFIXES = {".sln", ".slnx", ".csproj", ".fsproj", ".vbproj"}
_MAX_OUTPUT_BYTES = 512 * 1024
_TIMEOUT_SECONDS = 60
_LOGGER = logging.getLogger(__name__)


class DependencyPathError(Exception):
    pass


class DependencyPaths(BaseModel):
    package_id: str
    scope: str
    framework: str | None
    command: list[str]
    stdout: str
    stderr: str
    exit_code: int


def valid_package_id(package_id: str) -> bool:
    return _PACKAGE_ID.fullmatch(package_id) is not None


def repository_path(path: str | Path) -> Path:
    try:
        root = Path(path).resolve(strict=True)
    except (OSError, ValueError, RuntimeError) as error:
        raise DependencyPathError(f"Cannot resolve repository directory: {error}") from error
    if not root.is_dir():
        raise DependencyPathError("The repository path must be a directory.")
    return root


def _scope(root: Path, project_or_solution: str | None) -> Path:
    if project_or_solution is None:
        return root
    if not project_or_solution.strip():
        raise DependencyPathError("Project or solution must not be empty.")
    try:
        scope = (root / project_or_solution).resolve(strict=True)
    except (OSError, ValueError, RuntimeError) as error:
        raise DependencyPathError(f"Cannot resolve project or solution: {error}") from error
    if not scope.is_relative_to(root):
        raise DependencyPathError("Project or solution must be inside the configured repository.")
    if not scope.is_file() or scope.suffix.lower() not in _PROJECT_SUFFIXES:
        raise DependencyPathError("Select a project or solution file inside the repository.")
    return scope


async def _read_limited(stream: asyncio.StreamReader) -> bytes:
    output = bytearray()
    while chunk := await stream.read(16384):
        output.extend(chunk)
        if len(output) > _MAX_OUTPUT_BYTES:
            raise DependencyPathError("NuGet output exceeded the 512 KiB per-stream limit.")
    return bytes(output)


async def get_dependency_paths(
    root: Path,
    package_id: str,
    project_or_solution: str | None = None,
    framework: str | None = None,
) -> DependencyPaths:
    if not valid_package_id(package_id):
        raise DependencyPathError("Enter a valid NuGet package ID.")
    if framework is not None and not _FRAMEWORK.fullmatch(framework):
        raise DependencyPathError("Enter a valid target framework.")
    scope = _scope(root, project_or_solution)
    command = ["dotnet", "nuget", "why", str(scope), package_id]
    if framework is not None:
        command.extend(["--framework", framework])

    env = os.environ.copy()
    env["MSBUILDDISABLENODEREUSE"] = "1"
    try:
        process = await asyncio.create_subprocess_exec(
            *command, cwd=root, env=env,
            stdin=asyncio.subprocess.DEVNULL,
            stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
        )
    except OSError as error:
        raise DependencyPathError(f"Could not start dotnet: {error}") from error

    assert process.stdout is not None and process.stderr is not None
    tasks = [
        asyncio.create_task(_read_limited(process.stdout)),
        asyncio.create_task(_read_limited(process.stderr)),
        asyncio.create_task(process.wait()),
    ]
    try:
        stdout, stderr, exit_code = await asyncio.wait_for(
            asyncio.gather(*tasks), timeout=_TIMEOUT_SECONDS,
        )
    finally:
        for task in tasks:
            if not task.done():
                task.cancel()
        if process.returncode is None:
            try:
                process.kill()
            except ProcessLookupError:
                pass
            try:
                await asyncio.wait_for(process.wait(), timeout=3)
            except TimeoutError:
                _LOGGER.warning("Timed out waiting for the dotnet process to exit.")
        await asyncio.gather(*tasks, return_exceptions=True)

    stdout_text = stdout.decode("utf-8", errors="replace")
    stderr_text = stderr.decode("utf-8", errors="replace")
    if exit_code != 0:
        raise DependencyPathError(
            f"dotnet nuget why failed with exit code {exit_code}.\n"
            f"stdout:\n{stdout_text}\nstderr:\n{stderr_text}"
        )
    return DependencyPaths(
        package_id=package_id,
        scope=str(scope.relative_to(root)) if scope != root else ".",
        framework=framework,
        command=command,
        stdout=stdout_text,
        stderr=stderr_text,
        exit_code=exit_code,
    )
