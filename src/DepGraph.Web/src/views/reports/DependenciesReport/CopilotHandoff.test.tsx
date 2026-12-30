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
	expect(result?.prompt).toContain("Start with a read-only plan");
	expect(result?.prompt).toContain(
		"lookup reads the local OSV dataset without network access, so it does not require network approval",
	);
	expect(result?.prompt).toContain(
		"Do not edit files, run commands, access the network, or call get_dependency_paths without my approval",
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
