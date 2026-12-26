import { describe, expect, it } from "vitest";
import { edgePath, layoutGraph } from "./layout";
import type { GraphNode } from "./model";

function node(id: string, type: GraphNode["type"]): GraphNode {
	return { id, label: id, type, packageId: null, version: null };
}

describe("layoutGraph", () => {
	it("places projects equidistant around packages without package overlap", () => {
		const projects = Array.from({ length: 4 }, (_, i) =>
			node(`project${i}`, "project"),
		);
		const packages = Array.from({ length: 100 }, (_, i) =>
			node(`package${i}`, "package"),
		);
		const { width, height, positions } = layoutGraph(
			[...projects, ...packages],
			[],
		);
		const positionOf = (id: string) => {
			const position = positions[id];
			if (!position) throw new Error(`Missing position for ${id}`);
			return position;
		};
		const distances = projects.map((project) => {
			const position = positionOf(project.id);
			return Math.hypot(position.x - width / 2, position.y - height / 2);
		});
		expect(Math.max(...distances) - Math.min(...distances)).toBeLessThan(0.001);
		const radius = Math.min(...distances);
		for (const [i, packageNode] of packages.entries()) {
			const a = positionOf(packageNode.id);
			expect(Math.hypot(a.x - width / 2, a.y - height / 2)).toBeLessThan(
				radius,
			);
			for (const other of packages.slice(i + 1)) {
				const b = positionOf(other.id);
				expect(Math.abs(a.x - b.x) >= 150 || Math.abs(a.y - b.y) >= 44).toBe(
					true,
				);
			}
		}
	});

	it("connects the edges of nodes in the correct direction", () => {
		expect(
			edgePath({ x: 0, y: 0 }, { x: 300, y: 0 }, { x: 150, y: 0 }),
		).toMatch(/^M 75 0 C .* 225 0$/);
	});
});
