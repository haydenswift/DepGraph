import { expect, it } from "vitest";
import type { DependencyGraph } from "../../../model";
import { findPackagePaths } from "./paths";

it("finds direct, transitive, and project-reference paths without following cycles", () => {
	const graph: DependencyGraph = {
		project: "App",
		projectPath: "src/App.csproj",
		target: "net10.0",
		nodes: [
			{ key: "A/1", name: "A", version: "1", type: "package" },
			{ key: "B/2", name: "B", version: "2", type: "package" },
			{ key: "Lib/1", name: "Lib", version: "1", type: "project" },
		],
		roots: ["a/1", "Lib/1", "B/2"],
		edges: [
			{ source: "A/1", target: "B/2" },
			{ source: "B/2", target: "A/1" },
			{ source: "Lib/1", target: "B/2" },
		],
		warnings: [],
	};
	const result = findPackagePaths([graph], "b");
	expect(result.truncated).toBe(false);
	expect(
		result.groups[0]?.paths.map((path) => path.map((node) => node.name)),
	).toEqual([["A", "B"], ["Lib", "B"], ["B"]]);
	expect(findPackagePaths([graph], "missing").groups).toEqual([]);
});

it("marks results as truncated rather than enumerating unbounded paths", () => {
	const nodes = Array.from({ length: 101 }, (_, index) => ({
		key: `root${index}/1`,
		name: `root${index}`,
		version: "1",
		type: "package" as const,
	}));
	const graph: DependencyGraph = {
		project: "App",
		projectPath: "App.csproj",
		target: "net10.0",
		nodes: [
			...nodes,
			{ key: "end/1", name: "end", version: "1", type: "package" },
		],
		roots: nodes.map((node) => node.key),
		edges: nodes.map((node) => ({ source: node.key, target: "end/1" })),
		warnings: [],
	};
	const result = findPackagePaths([graph], "end");
	expect(result.groups[0]?.paths).toHaveLength(100);
	expect(result.truncated).toBe(true);
});

it("reports when a path exceeds the dependency depth limit", () => {
	const nodes = Array.from({ length: 41 }, (_, index) => ({
		key: `node${index}/1`,
		name: `node${index}`,
		version: "1",
		type: "package" as const,
	}));
	const graph: DependencyGraph = {
		project: "App",
		projectPath: "App.csproj",
		target: "net10.0",
		nodes,
		roots: ["node0/1"],
		edges: nodes.slice(0, -1).map((node, index) => ({
			source: node.key,
			target: `node${index + 1}/1`,
		})),
		warnings: [],
	};
	expect(findPackagePaths([graph], "node40")).toEqual({
		groups: [],
		truncated: true,
	});
});

it("bounds exploration of cyclic graphs even when no simple path is found", () => {
	const names = [
		"root",
		...Array.from({ length: 10 }, (_, index) => `n${index}`),
	];
	const nodes = [...names, "end"].map((name) => ({
		key: name,
		name,
		version: "1",
		type: "package" as const,
	}));
	const graph: DependencyGraph = {
		project: "App",
		projectPath: "App.csproj",
		target: "net10.0",
		nodes,
		roots: ["root"],
		edges: [
			...names.flatMap((source) =>
				names
					.filter((target) => target !== source)
					.map((target) => ({ source, target })),
			),
			{ source: "root", target: "end" },
		],
		warnings: [],
	};
	expect(findPackagePaths([graph], "end")).toEqual({
		groups: [],
		truncated: true,
	});
});
