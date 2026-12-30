import { GraphExplorer } from "../../../components/graph/GraphExplorer";
import type { GraphNode, GraphReport } from "../../../model";
import { DependencyDetails } from "./DependencyDetails";

interface DependenciesReportProps {
	report: GraphReport;
	hidden: boolean;
	initialPackageId?: string;
	direct: boolean;
	transitive: boolean;
	onDirectChange: (value: boolean) => void;
	onTransitiveChange: (value: boolean) => void;
	onPlanResolution: (packageId: string) => void;
}

export function DependenciesReport({
	report,
	hidden,
	initialPackageId,
	direct,
	transitive,
	onDirectChange,
	onTransitiveChange,
	onPlanResolution,
}: DependenciesReportProps) {
	return (
		<GraphExplorer
			report={report}
			view="dependency"
			hidden={hidden}
			initialPackageId={initialPackageId}
			direct={direct}
			transitive={transitive}
			onDirectChange={onDirectChange}
			onTransitiveChange={onTransitiveChange}
			renderDetails={(node: GraphNode | undefined) => (
				<DependencyDetails
					node={node}
					report={report}
					onPlanResolution={onPlanResolution}
				/>
			)}
		/>
	);
}
