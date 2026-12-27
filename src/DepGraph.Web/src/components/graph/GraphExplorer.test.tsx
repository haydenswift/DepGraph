import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import type { GraphReport, GraphView } from "../../model";
import { GraphExplorer } from "./GraphExplorer";

const report: GraphReport = {
	schemaVersion: 1,
	nodes: [],
	edges: [],
	architectureEdges: [],
	evidence: [],
	packages: [],
	workspaceWarnings: [],
	workspaceWarningsAvailable: true,
	analysisHealth: null,
	dependencyGraphs: [],
	solution: "Example.sln",
	analyzedAt: "",
	architectureAvailable: true,
};

function render(view: GraphView) {
	return renderToStaticMarkup(
		<GraphExplorer
			report={report}
			view={view}
			hidden={false}
			direct={true}
			transitive={true}
			onDirectChange={() => {}}
			onTransitiveChange={() => {}}
			renderDetails={() => null}
		/>,
	);
}

it("provides an accessible resize handle only for dependency details", () => {
	const dependency = render("dependency");
	expect(dependency).toContain("<hr");
	expect(dependency).toContain('aria-controls="dependency-details"');
	expect(dependency).toContain('aria-valuenow="340"');
	expect(render("architecture")).not.toContain("<hr");
});
