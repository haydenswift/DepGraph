import { expect, it } from "vitest";
import type { GraphReport } from "./model";
import { filterGraph } from "./model";

it("filters package relationships without losing the connected project", () => {
	const report: GraphReport = {
		nodes: [
			{
				id: "project:App",
				label: "App",
				type: "project",
				packageId: null,
				version: null,
			},
			{
				id: "package:Json",
				label: "Json 1",
				type: "package",
				packageId: "Json",
				version: "1",
			},
		],
		edges: [{ source: "project:App", target: "package:Json", kind: "direct" }],
		architectureEdges: [],
		evidence: [],
		packages: [],
		solution: "",
		analyzedAt: "",
		architectureAvailable: true,
	};
	expect(
		filterGraph(report, "dependency", "json", true, true).nodes,
	).toHaveLength(2);
	expect(
		filterGraph(report, "dependency", "json", false, true).edges,
	).toHaveLength(0);
});
