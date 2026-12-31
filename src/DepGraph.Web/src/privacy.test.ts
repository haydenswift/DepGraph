import { afterEach, expect, it, vi } from "vitest";
import { getPrivacy, refreshOsv, savePrivacy } from "./privacy";

afterEach(() => vi.unstubAllGlobals());

it("saves settings and explicitly refreshes through the authenticated local API", async () => {
	const settings = {
		osvLookupEnabled: true,
		osvDownloadEnabled: true,
		resolutionSnapshotsEnabled: false,
		externalNugetCacheEnabled: false,
		mcpDependencyPathsEnabled: true,
		mcpAdvisoryLookupEnabled: true,
		mcpResolutionComparisonEnabled: true,
		mcpShippingInspectionEnabled: true,
		mcpRemediationEnabled: false,
	};
	const status = { settings, datasetAvailable: false, datasetUpdatedAt: null };
	const fetch = vi
		.fn()
		.mockImplementation(() => Promise.resolve(Response.json(status)));
	vi.stubGlobal("fetch", fetch);
	await expect(savePrivacy("token", settings)).resolves.toEqual(status);
	await refreshOsv("token");
	expect(fetch).toHaveBeenNthCalledWith(
		1,
		"/api/privacy",
		expect.objectContaining({
			method: "PUT",
			headers: {
				"X-DepGraph-Token": "token",
				"Content-Type": "application/json",
			},
			body: JSON.stringify(settings),
		}),
	);
	expect(fetch).toHaveBeenNthCalledWith(
		2,
		"/api/privacy/osv/refresh",
		expect.objectContaining({
			method: "POST",
			headers: { "X-DepGraph-Token": "token" },
		}),
	);
});

it("surfaces API errors and rejects malformed status", async () => {
	vi.stubGlobal(
		"fetch",
		vi
			.fn()
			.mockResolvedValueOnce(
				Response.json({ detail: "Download disabled" }, { status: 403 }),
			)
			.mockResolvedValueOnce(Response.json({ settings: {} })),
	);
	await expect(refreshOsv("token")).rejects.toThrow("Download disabled");
	await expect(getPrivacy("token")).rejects.toThrow(
		"Invalid privacy settings response",
	);
});
