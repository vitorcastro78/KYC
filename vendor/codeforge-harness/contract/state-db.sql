-- Shared state.db schema. user_version 9. Requires FTS5.
PRAGMA journal_mode=WAL;
PRAGMA busy_timeout=5000;
PRAGMA foreign_keys=ON;

CREATE TABLE IF NOT EXISTS sessions (
	id TEXT PRIMARY KEY,
	workspace TEXT,
	title TEXT NOT NULL,
	task TEXT NOT NULL,
	state TEXT NOT NULL,
	model TEXT,
	server TEXT,
	created_at TEXT NOT NULL,
	updated_at TEXT NOT NULL,
	rolling_summary TEXT,
	stable_facts TEXT,
	tldr TEXT,
	goal_text TEXT,
	goal_status TEXT,
	chat_mode TEXT
);
CREATE TABLE IF NOT EXISTS messages (
	session_id TEXT NOT NULL,
	idx INTEGER NOT NULL,
	role TEXT NOT NULL,
	content TEXT NOT NULL,
	reasoning TEXT,
	checkpoint TEXT,
	timings_json TEXT,
	ts TEXT NOT NULL,
	attachments_json TEXT,
	llm_content TEXT,
	PRIMARY KEY (session_id, idx)
);
CREATE TABLE IF NOT EXISTS tool_traces (
	session_id TEXT NOT NULL,
	idx INTEGER NOT NULL,
	id TEXT NOT NULL,
	name TEXT NOT NULL,
	args TEXT NOT NULL,
	output TEXT NOT NULL,
	success INTEGER NOT NULL,
	error TEXT,
	duration_ms INTEGER NOT NULL,
	ts TEXT NOT NULL,
	turn INTEGER,
	PRIMARY KEY (session_id, idx)
);
CREATE TABLE IF NOT EXISTS session_checkpoints (
	session_id TEXT NOT NULL,
	id TEXT NOT NULL,
	reason TEXT NOT NULL,
	created_at TEXT NOT NULL,
	message_count INTEGER NOT NULL,
	tool_trace_count INTEGER NOT NULL,
	rolling_summary TEXT,
	pending_tool_call TEXT,
	PRIMARY KEY (session_id, id)
);
CREATE TABLE IF NOT EXISTS blobs (
	hash TEXT PRIMARY KEY,
	content TEXT NOT NULL,
	size INTEGER NOT NULL,
	created_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS json_imports (
	session_id TEXT PRIMARY KEY,
	json_mtime INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS file_checkpoints (
	session_id TEXT NOT NULL,
	turn INTEGER NOT NULL,
	seq INTEGER NOT NULL,
	path TEXT NOT NULL,
	kind TEXT NOT NULL,
	blob_hash TEXT NOT NULL,
	after_hash TEXT,
	accepted INTEGER NOT NULL DEFAULT 0,
	PRIMARY KEY (session_id, turn, path)
);
CREATE VIRTUAL TABLE IF NOT EXISTS sessions_fts USING fts5(
	session_id UNINDEXED,
	title,
	task,
	tldr,
	body,
	tokenize = "unicode61 remove_diacritics 2",
	prefix = "2 3"
);
CREATE TABLE IF NOT EXISTS plan_links (
	plan_id TEXT NOT NULL,
	session_id TEXT NOT NULL,
	role TEXT NOT NULL,
	ts TEXT NOT NULL,
	PRIMARY KEY (plan_id, session_id, role)
);
CREATE TABLE IF NOT EXISTS ai_code_hashes (
	hash TEXT NOT NULL,
	path TEXT NOT NULL,
	session_id TEXT,
	model TEXT,
	ts TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ai_code_hashes_hash ON ai_code_hashes(hash);
CREATE TABLE IF NOT EXISTS scored_commits (
	sha TEXT PRIMARY KEY,
	lines_added INTEGER NOT NULL,
	ai_lines INTEGER NOT NULL,
	human_lines INTEGER NOT NULL,
	pct REAL NOT NULL,
	ts TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS tool_protocol (
	session_id TEXT NOT NULL,
	idx INTEGER NOT NULL,
	turn INTEGER NOT NULL,
	role TEXT NOT NULL,
	tool_call_id TEXT,
	name TEXT,
	content TEXT NOT NULL,
	tool_calls_json TEXT,
	PRIMARY KEY (session_id, idx)
);
PRAGMA user_version = 9;
