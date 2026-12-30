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

it("marks only packages with reported advisories red and labels them accessibly", () => {
	const data: GraphReport = {
		...report,
		nodes: [
			{
				id: "project:App",
				label: "App",
				type: "project",
				packageId: null,
				version: null,
			},
			{
				id: "package:A",
				label: "A 2",
				type: "package",
				packageId: "A",
				version: "2",
			},
			{
				id: "package:B",
				label: "B 1",
				type: "package",
				packageId: "B",
				version: "1",
			},
		],
		vulnerabilityAudit: {
			checkedAt: "2026-01-01T00:00:00Z",
			sourceCount: 1,
			error: null,
			findings: [
				{
					packageId: "a",
					version: "1",
					projectPath: "App.csproj",
					framework: "net10.0",
					severity: "High",
					advisory: "https://example.test/a",
				},
			],
		},
	};
	const html = renderToStaticMarkup(
		<GraphExplorer
			report={data}
			view="dependency"
			hidden={false}
			direct={true}
			transitive={true}
			onDirectChange={() => {}}
			onTransitiveChange={() => {}}
			renderDetails={() => null}
		/>,
	);
	expect(html).toContain('class="node package vulnerable"');
	expect(html).toContain('aria-label="A 2, known vulnerability reported"');
	expect(html).toContain('class="node package"');
	expect(html).toContain('class="node project"');
	expect(html).toContain("Vulnerable package");
});
