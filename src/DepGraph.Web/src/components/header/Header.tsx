import type { GraphReport } from "../../model";
import styles from "./Header.module.css";

export default function Header({ report }: { report: GraphReport }) {
    return (
        <header className={styles.header}>
            <h1>DepGraph Dashboard</h1>
            <div className={styles.meta}>
                <div>{report.solution}</div>
                <div>{report.analyzedAt}</div>
            </div>
        </header>
    );
}