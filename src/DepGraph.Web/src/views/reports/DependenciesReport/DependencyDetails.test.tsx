import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import type { GraphNode, GraphReport } from "../../../model";
import { DependencyDetails } from "./DependencyDetails";

const packageNode: GraphNode = {
	id: "pkg-a",
	label: "A",
	type: "package",
	packageId: "A",
	version: "1",
};
const projectNode: GraphNode = {
	id: "project",
	label: "App",
	type: "project",
	packageId: null,
	version: null,
};
const report: GraphReport = {
	schemaVersion: 1,
	nodes: [packageNode, projectNode],
	edges: [],
	architectureEdges: [],
	evidence: [
		{
			packageId: "A",
			projectName: "App",
			file: "App.cs",
			line: 12,
			symbol: "A.Use",
			confidence: "high",
			isDirect: true,
		},
		{
			packageId: "B",
			projectName: "Other",
			file: "Other.cs",
			line: 5,
			symbol: "B.Use",
			confidence: "high",
			isDirect: false,
		},
	],
	packages: [],
	workspaceWarnings: [],
	workspaceWarningsAvailable: true,
	analysisHealth: {
		projectOutcomes: [
			{
				name: "Skipped",
				path: null,
				status: "skipped",
				reason: "unavailable",
				packageAssetsPresent: null,
			},
		],
		restoreWarnings: [],
	},
	dependencyGraphs: [
		{
			project: "App",
			projectPath: "src/App.csproj",
			target: "net10.0",
			nodes: [
				{ key: "B/2", name: "B", version: "2", type: "package" },
				{ key: "A/1", name: "A", version: "1", type: "package" },
			],
			roots: ["B/2"],
			edges: [{ source: "B/2", target: "A/1" }],
			warnings: ["Missing relationship"],
		},
	],
	solution: "Example.sln",
	analyzedAt: "2026-01-01",
	architectureAvailable: true,
};

function render(node: GraphNode | undefined, data = report) {
	return renderToStaticMarkup(<DependencyDetails node={node} report={data} />);
}

it("shows selected package usage, paths, and completeness warnings", () => {
	const html = render(packageNode);
	expect(html).toContain("<summary>Usage evidence</summary>");
	expect(html).toContain("<summary>Why this package?</summary>");
	expect(html).toContain("Download AI context bundle");
	expect(html).toContain("App.cs:12");
	expect(html).not.toContain("Other.cs");
	expect(html).toContain("src/App.csproj");
	expect(html).toContain("net10.0");
	expect(html).toContain("B 2 (package)");
	expect(html).toContain("A 1 (package)");
	expect(html).toContain("Some project dependency paths may be missing");
	expect(html).toContain("Missing relationship");
});

it("shows project usage while requiring a package for paths", () => {
	const html = render(projectNode);
	expect(html).toContain("App.cs:12");
	expect(html).not.toContain("Other.cs");
	expect(html).toContain("Select a package node");
	expect(html).not.toContain("Download AI context bundle");
	expect(html).not.toContain("Missing relationship");
});

it("distinguishes unrecorded path data from no matching paths", () => {
	expect(render(packageNode, { ...report, dependencyGraphs: null })).toContain(
		"Dependency paths were not recorded",
	);
	expect(render(packageNode, { ...report, dependencyGraphs: [] })).toContain(
		"No path was recorded for A",
	);
	expect(render(undefined)).toContain("Select a node");
});

it("makes truncated results visible", () => {
	const nodes = Array.from({ length: 41 }, (_, index) => ({
		key: `node${index}`,
		name: index === 40 ? "A" : `node${index}`,
		version: "1",
		type: "package" as const,
	}));
	const graph = {
		project: "App",
		projectPath: "App.csproj",
		target: "net10.0",
		nodes,
		roots: ["node0"],
		edges: nodes.slice(0, -1).map((node, index) => ({
			source: node.key,
			target: `node${index + 1}`,
		})),
		warnings: [],
	};
	expect(
		render(packageNode, { ...report, dependencyGraphs: [graph] }),
	).toContain("Results are limited to 100 paths");
});

it("shows matching advisory details and explains aggregate package versions", () => {
	const html = render(packageNode, {
		...report,
		vulnerabilityAudit: {
			checkedAt: "2026-01-01T00:00:00Z",
			sourceCount: 1,
			error: "A source could not be reached",
			findings: [
				{
					packageId: "a",
					version: "1",
					projectPath: "App.csproj",
					framework: "net8.0",
					severity: "High",
					advisory: "https://example.test/advisory",
				},
				{
					packageId: "B",
					version: "2",
					projectPath: "Other.csproj",
					framework: "net10.0",
					severity: "Low",
					advisory: "https://example.test/other",
				},
			],
		},
	});
	expect(html).toContain("<summary>Vulnerabilities (1)</summary>");
	expect(html).toContain("A source could not be reached");
	expect(html).toContain("net8.0");
	expect(html).toContain("https://example.test/advisory");
	expect(html).not.toContain("https://example.test/other");
	expect(html).toContain("not necessarily every version");
	expect(html).toContain("Source coverage and data freshness are not verified");
});

it("offers resolution only for a package with recorded findings", () => {
	const audit = {
		checkedAt: "2026-01-01T00:00:00Z",
		sourceCount: 1,
		error: null,
		findings: [
			{
				packageId: "A",
				version: "1",
				projectPath: "App.csproj",
				framework: "net10.0",
				severity: "High",
				advisory: "https://example.test/a",
			},
		],
	};
	const data = { ...report, vulnerabilityAudit: audit };
	expect(
		renderToStaticMarkup(
			<DependencyDetails
				node={packageNode}
				report={data}
				onPlanResolution={() => {}}
			/>,
		),
	).toContain("Plan resolution");
	expect(
		renderToStaticMarkup(
			<DependencyDetails
				node={projectNode}
				report={data}
				onPlanResolution={() => {}}
			/>,
		),
	).not.toContain("Plan resolution");
	expect(
		renderToStaticMarkup(
			<DependencyDetails
				node={packageNode}
				report={report}
				onPlanResolution={() => {}}
			/>,
		),
	).not.toContain("Plan resolution");
});

it("does not describe absent or empty audit data as safe", () => {
	expect(render(packageNode)).toContain(
		"Vulnerability information was not recorded",
	);
	expect(
		render(packageNode, {
			...report,
			vulnerabilityAudit: {
				checkedAt: "2026-01-01T00:00:00Z",
				sourceCount: 0,
				findings: [],
				error: null,
			},
		}),
	).toContain("Unknown: no advisories were reported");
	expect(
		render(packageNode, {
			...report,
			vulnerabilityAudit: {
				checkedAt: "2026-01-01T00:00:00Z",
				sourceCount: 0,
				findings: [],
				error: "Source unavailable",
			},
		}),
	).toContain("Unknown: the vulnerability check did not complete reliably");
});
