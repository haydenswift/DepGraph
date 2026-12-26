
import styles from "./Summary.module.css";

export default function Summary({ warnings }: { warnings: string[] }) {

    return (
        <div className={styles.summary}>
            <details>
                <summary>
                    Analysis warnings ({warnings.length}) — results may be incomplete
                </summary>
                <pre className={styles.warning} style={{ whiteSpace: "pre-wrap" }}>{warnings.join("\n\n")}</pre>
            </details>
        </div>
    );
}