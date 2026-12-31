export interface PrivacySettings {
	osvLookupEnabled: boolean;
	osvDownloadEnabled: boolean;
	resolutionSnapshotsEnabled: boolean;
	externalNugetCacheEnabled: boolean;
	mcpDependencyPathsEnabled: boolean;
	mcpAdvisoryLookupEnabled: boolean;
	mcpResolutionComparisonEnabled: boolean;
	mcpShippingInspectionEnabled: boolean;
	mcpRemediationEnabled: boolean;
}

export interface PrivacyStatus {
	settings: PrivacySettings;
	datasetAvailable: boolean;
	datasetUpdatedAt: string | null;
}

function isRecord(value: unknown): value is Record<string, unknown> {
	return typeof value === "object" && value !== null && !Array.isArray(value);
}

async function request(
	token: string,
	path: string,
	method: "GET" | "PUT" | "POST",
	body?: PrivacySettings,
	signal?: AbortSignal,
): Promise<PrivacyStatus> {
	const response = await fetch(path, {
		method,
		headers: {
			"X-DepGraph-Token": token,
			...(body ? { "Content-Type": "application/json" } : {}),
		},
		body: body ? JSON.stringify(body) : undefined,
		signal,
	});
	const result: unknown = response.headers.get("content-type")?.includes("json")
		? await response.json()
		: null;
	if (!response.ok)
		throw new Error(
			isRecord(result) && typeof result.detail === "string"
				? result.detail
				: `Local service returned HTTP ${response.status}.`,
		);
	if (
		!isRecord(result) ||
		!isRecord(result.settings) ||
		typeof result.settings.osvLookupEnabled !== "boolean" ||
		typeof result.settings.osvDownloadEnabled !== "boolean" ||
		typeof result.settings.resolutionSnapshotsEnabled !== "boolean" ||
		typeof result.settings.externalNugetCacheEnabled !== "boolean" ||
		typeof result.settings.mcpDependencyPathsEnabled !== "boolean" ||
		typeof result.settings.mcpAdvisoryLookupEnabled !== "boolean" ||
		typeof result.settings.mcpResolutionComparisonEnabled !== "boolean" ||
		typeof result.settings.mcpShippingInspectionEnabled !== "boolean" ||
		typeof result.settings.mcpRemediationEnabled !== "boolean" ||
		typeof result.datasetAvailable !== "boolean" ||
		!(
			result.datasetUpdatedAt === null ||
			typeof result.datasetUpdatedAt === "string"
		)
	)
		throw new Error("Invalid privacy settings response.");
	return {
		settings: {
			osvLookupEnabled: result.settings.osvLookupEnabled,
			osvDownloadEnabled: result.settings.osvDownloadEnabled,
			resolutionSnapshotsEnabled: result.settings.resolutionSnapshotsEnabled,
			externalNugetCacheEnabled: result.settings.externalNugetCacheEnabled,
			mcpDependencyPathsEnabled: result.settings.mcpDependencyPathsEnabled,
			mcpAdvisoryLookupEnabled: result.settings.mcpAdvisoryLookupEnabled,
			mcpResolutionComparisonEnabled:
				result.settings.mcpResolutionComparisonEnabled,
			mcpShippingInspectionEnabled:
				result.settings.mcpShippingInspectionEnabled,
			mcpRemediationEnabled: result.settings.mcpRemediationEnabled,
		},
		datasetAvailable: result.datasetAvailable,
		datasetUpdatedAt: result.datasetUpdatedAt,
	};
}

export const getPrivacy = (token: string, signal?: AbortSignal) =>
	request(token, "/api/privacy", "GET", undefined, signal);

export const savePrivacy = (token: string, settings: PrivacySettings) =>
	request(token, "/api/privacy", "PUT", settings);

export const refreshOsv = (token: string) =>
	request(token, "/api/privacy/osv/refresh", "POST");
