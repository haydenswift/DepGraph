import { expect, it } from "vitest";
import type { GraphReport } from "./model";
import { filterGraph, parseGraphReport } from "./model";

it("filters package relationships without losing the connected project", () => {
	const report: GraphReport = {
		schemaVersion: 1,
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
		workspaceWarnings: [],
		workspaceWarningsAvailable: true,
		analysisHealth: null,
		dependencyGraphs: null,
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
	expect(parseGraphReport(JSON.stringify(report))).toEqual(report);
	const { dependencyGraphs: _, ...legacyReport } = report;
	expect(
		parseGraphReport(JSON.stringify(legacyReport)).dependencyGraphs,
	).toBeNull();
	expect(() =>
		parseGraphReport(
			JSON.stringify({
				...report,
				dependencyGraphs: [
					{
						project: "App",
						projectPath: "App.csproj",
						target: "net10.0",
						nodes: [],
						roots: ["missing"],
						edges: [],
						warnings: [],
					},
				],
			}),
		),
	).toThrow("incomplete or invalid");
	expect(() =>
		parseGraphReport(JSON.stringify({ ...report, workspaceWarnings: [null] })),
	).toThrow("incomplete or invalid");
	const health = {
		projectOutcomes: [
			{
				name: "App",
				path: "App.csproj",
				status: "analyzed",
				reason: null,
				packageAssetsPresent: false,
			},
			{
				name: "Skipped",
				path: null,
				status: "skipped",
				reason: "No path",
				packageAssetsPresent: null,
			},
		],
		restoreWarnings: ["Restore warning"],
	};
	expect(
		parseGraphReport(JSON.stringify({ ...report, analysisHealth: health }))
			.analysisHealth,
	).toEqual(health);
	expect(() =>
		parseGraphReport(
			JSON.stringify({
				...report,
				analysisHealth: {
					...health,
					projectOutcomes: [{ ...health.projectOutcomes[1], reason: null }],
				},
			}),
		),
	).toThrow("incomplete or invalid");
});

it("rejects malformed or unsupported embedded graph data", () => {
	expect(() => parseGraphReport("{")).toThrow("not valid JSON");
	expect(() => parseGraphReport('{"schemaVersion":2}')).toThrow(
		"Unsupported report schema version",
	);
	expect(() => parseGraphReport('{"schemaVersion":1,"nodes":null}')).toThrow(
		"incomplete or invalid",
	);
});

it("validates optional audit data and rejects unsafe advisory links", () => {
	const report = {
		schemaVersion: 1,
		nodes: [],
		edges: [],
		architectureEdges: [],
		evidence: [],
		packages: [],
		workspaceWarnings: [],
		workspaceWarningsAvailable: true,
		analysisHealth: null,
		dependencyGraphs: null,
		solution: "",
		analyzedAt: "",
		architectureAvailable: true,
		vulnerabilityAudit: {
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
					advisory: "https://example.test/advisory",
				},
			],
		},
	};
	expect(parseGraphReport(JSON.stringify(report)).vulnerabilityAudit).toEqual(
		report.vulnerabilityAudit,
	);
	const unsafe = {
		...report,
		vulnerabilityAudit: {
			...report.vulnerabilityAudit,
			findings: report.vulnerabilityAudit.findings.map((finding) => ({
				...finding,
				advisory: "javascript:alert(1)",
			})),
		},
	};
	expect(() => parseGraphReport(JSON.stringify(unsafe))).toThrow(
		"incomplete or invalid",
	);
});
