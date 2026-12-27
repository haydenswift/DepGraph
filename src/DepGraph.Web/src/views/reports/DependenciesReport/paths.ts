import type { DependencyGraph, DependencyNode } from "../../../model";

export interface PackagePaths {
	graph: DependencyGraph;
	paths: DependencyNode[][];
}

export function findPackagePaths(
	graphs: DependencyGraph[],
	packageId: string,
): { groups: PackagePaths[]; truncated: boolean } {
	const groups: PackagePaths[] = [];
	let count = 0;
	let steps = 0;
	let truncated = false;
	const maximumPaths = 100;
	const maximumDepth = 40;
	const maximumSteps = 50000;
	const selected = packageId.toLowerCase();
	if (!selected) return { groups, truncated };

	for (const graph of graphs) {
		const nodes = new Map(
			graph.nodes.map((node) => [node.key.toLowerCase(), node]),
		);
		const targets = graph.nodes
			.filter(
				(node) =>
					node.type === "package" && node.name.toLowerCase() === selected,
			)
			.map((node) => node.key.toLowerCase());
		const forward = new Map<string, Set<string>>();
		const reverse = new Map<string, Set<string>>();
		for (const edge of graph.edges) {
			const source = edge.source.toLowerCase();
			const target = edge.target.toLowerCase();
			if (!forward.has(source)) forward.set(source, new Set());
			if (!reverse.has(target)) reverse.set(target, new Set());
			forward.get(source)?.add(target);
			reverse.get(target)?.add(source);
		}
		const reachable = new Set(targets);
		const pending = [...targets];
		while (pending.length > 0) {
			const key = pending.pop();
			if (!key) continue;
			for (const parent of reverse.get(key) ?? []) {
				if (!reachable.has(parent)) {
					reachable.add(parent);
					pending.push(parent);
				}
			}
		}

		const paths: DependencyNode[][] = [];
		const visit = (key: string, path: DependencyNode[], seen: Set<string>) => {
			if (steps >= maximumSteps) {
				truncated = true;
				return;
			}
			steps++;
			const node = nodes.get(key);
			if (!node || !reachable.has(key) || seen.has(key)) return;
			const next = [...path, node];
			if (node.type === "package" && node.name.toLowerCase() === selected) {
				if (count >= maximumPaths) {
					truncated = true;
					return;
				}
				paths.push(next);
				count++;
				return;
			}
			const nextSeen = new Set(seen).add(key);
			for (const child of forward.get(key) ?? []) {
				if (steps >= maximumSteps) {
					truncated = true;
					break;
				}
				if (!reachable.has(child) || nextSeen.has(child)) continue;
				if (next.length >= maximumDepth || count >= maximumPaths) {
					truncated = true;
					continue;
				}
				visit(child, next, nextSeen);
			}
		};
		for (const root of new Set(graph.roots.map((key) => key.toLowerCase()))) {
			if (steps >= maximumSteps) {
				truncated = true;
				break;
			}
			visit(root, [], new Set());
		}
		if (paths.length > 0) groups.push({ graph, paths });
	}

	return { groups, truncated };
}
