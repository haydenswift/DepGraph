import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import type { VulnerabilityFinding } from "../../../model";
import { CopilotHandoff, createCopilotHandoff } from "./CopilotHandoff";

const finding: VulnerabilityFinding = {
	packageId: "Example.Package",
	version: "1.2.3",
	projectPath: "private/App.csproj",
	framework: "net10.0",
	severity: "High",
	advisory: "https://example.test/advisory",
};

it("creates a reviewable VS Code prompt without embedding repository evidence", () => {
	const result = createCopilotHandoff("Example.Package", [finding]);
	expect(result).not.toBeNull();
	const link = new URL(result?.uri ?? "");
	expect(link.protocol).toBe("vscode:");
	expect(link.host.toLowerCase()).toBe("github.copilot-chat");
	expect(link.pathname).toBe("/chat");
	expect(link.searchParams.get("prompt")).toBe(result?.prompt);
	expect(result?.prompt).toContain("Example.Package");
	expect(result?.prompt).toContain("1.2.3");
	expect(result?.prompt).toContain("wait for confirmation");
	for (const tool of [
		"lookup_osv_advisories",
		"get_dependency_paths",
		"compare_dependency_resolutions",
		"inspect_shipping_artifacts",
		"find_remediating_parent_versions",
	])
		expect(result?.prompt).toContain(tool);
	expect(result?.prompt).toContain(
		"Do not invent missing inputs, bypass disabled tools",
	);
	expect(result?.prompt).toContain(
		"can evaluate project code, write files and access configured sources",
	);
	expect(result?.prompt).toContain("unknown breaking changes");
	expect(result?.prompt).toContain(
		"tested snapshots from untested cache metadata",
	);
	expect(result?.prompt).toContain(
		"ask for my approval before making package upgrades or code changes",
	);
	expect(result?.uri).not.toContain("private");
	expect(result?.uri).not.toContain("example.test");
});

it("rejects unsafe package IDs and reports omitted versions", () => {
	expect(createCopilotHandoff("bad\ninstruction", [finding])).toBeNull();
	const result = createCopilotHandoff("Example.Package", [
		{ ...finding, version: "1.0\ninstruction" },
	]);
	expect(result?.prompt).toContain("1 version(s) were omitted");
	expect(result?.prompt).not.toContain("1.0\ninstruction");
});

it("offers a review before opening Copilot", () => {
	const html = renderToStaticMarkup(
		<CopilotHandoff packageId="Example.Package" findings={[finding]} />,
	);
	expect(html).toContain("Investigate with Copilot");
	expect(html).toContain('aria-expanded="false"');
	expect(html).not.toContain("Close Copilot handoff");
	expect(html).not.toContain("vscode://");
});
