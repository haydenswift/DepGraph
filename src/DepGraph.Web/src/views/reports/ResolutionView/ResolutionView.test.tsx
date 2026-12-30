import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import type { GraphReport } from "../../../model";
import { ResolutionView } from "./ResolutionView";

const report: GraphReport = {
	schemaVersion: 1,
	nodes: [
		{
			id: "package:Child",
			label: "Child 1.0",
			type: "package",
			packageId: "Child",
			version: "1.0",
		},
	],
	edges: [],
	architectureEdges: [],
	evidence: [],
	packages: [],
	workspaceWarnings: [],
	workspaceWarningsAvailable: true,
	analysisHealth: null,
	solution: "Example.sln",
	analyzedAt: "",
	architectureAvailable: true,
	vulnerabilityAudit: {
		checkedAt: "2026-01-01T00:00:00Z",
		sourceCount: 1,
		error: "Source unavailable",
		findings: [
			{
				packageId: "Child",
				version: "1.0",
				projectPath: "App.csproj",
				framework: "net10.0",
				severity: "High",
				advisory: "https://example.test/advisory",
			},
		],
	},
	dependencyGraphs: [
		{
			project: "App",
			projectPath: "App.csproj",
			target: "net10.0",
			nodes: [
				{ key: "Parent/1", name: "Parent", version: "1", type: "package" },
				{ key: "Child/1", name: "Child", version: "1", type: "package" },
			],
			roots: ["Parent/1"],
			edges: [{ source: "Parent/1", target: "Child/1" }],
			warnings: [],
		},
	],
};

function render(packageId: string, data = report) {
	return renderToStaticMarkup(
		<ResolutionView
			report={data}
			packageId={packageId}
			onBack={() => {}}
			onOpenAi={() => {}}
		/>,
	);
}

it("shows advisory evidence, dependency paths and read-only guidance", () => {
	const html = render("child");
	expect(html).toContain("Plan resolution: child");
	expect(html).toContain("https://example.test/advisory");
	expect(html).toContain("Source unavailable");
	expect(html).toContain("Parent 1 (package)");
	expect(html).toContain("fixed versions are not recorded");
	expect(html).toContain("read-only");
	expect(html).toContain("Open AI upgrade plan");
	expect(html).toContain("explicitly approve");
});

it("shows a clear error for a missing package and missing paths", () => {
	expect(render("missing")).toContain("This package is not present");
	expect(render("Child", { ...report, dependencyGraphs: null })).toContain(
		"Dependency paths were not recorded",
	);
});
