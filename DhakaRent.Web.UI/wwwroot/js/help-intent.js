// Classify a free-form question by its nearest labeled examples in a TF-IDF space.
// Character trigrams give partial credit for inflections and transliteration variants.
const stop = new Set(("a an the what where how do does is my i can to for in of on and you me with want would like " +
    "ami amar amr kivabe kibhabe korbo korte chai kothay keno ki ta er e te jonno hobe korben " +
    "আমি আমার কী কি কিভাবে কীভাবে কোথায় কোথায় করতে চাই করব কেমন জন্য কেন").split(" "));

function features(text) {
    const words = text.normalize("NFC").toLowerCase().match(/[\p{L}\p{M}\p{N}]+/gu) || [];
    const vector = new Map();
    for (const word of new Set(words.filter(w => !stop.has(w) && w.length > 1))) {
        vector.set("w:" + word, 2.4);
        const padded = "^" + word + "$";
        for (let i = 0; i < padded.length - 2; i++) vector.set(padded.slice(i, i + 3), 1);
    }
    return vector;
}

export function trainClassifier(guides) {
    const samples = guides.flatMap(guide => [guide.title.en, guide.title.bn, ...guide.examples]
        .map(label => ({ guide, vector: features(label) })));
    const counts = new Map();
    for (const { vector } of samples) {
        for (const key of vector.keys()) counts.set(key, (counts.get(key) || 0) + 1);
    }
    function normalize(vector) {
        let squares = 0;
        for (const [key, value] of vector) {
            const weight = value * (1 + Math.log((samples.length + 1) / (1 + (counts.get(key) || 0))));
            vector.set(key, weight);
            squares += weight * weight;
        }
        if (squares > 0) for (const [key, value] of vector) vector.set(key, value / Math.sqrt(squares));
        return vector;
    }
    for (const sample of samples) normalize(sample.vector);
    return function rank(question, role, previous) {
        const query = normalize(features(question));
        const scores = new Map();
        for (const { guide, vector } of samples) {
            let score = 0;
            for (const [key, value] of query) score += value * (vector.get(key) || 0);
            if (guide.roles.includes(role) || guide.roles.includes("all")) score *= 1.16;
            if (guide.id === previous) score *= 1.05;
            scores.set(guide, Math.max(scores.get(guide) || 0, score));
        }
        return [...scores].map(([guide, score]) => ({ guide, score })).sort((a, b) => b.score - a.score);
    };
}
