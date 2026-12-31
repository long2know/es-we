-- RetroAssembly d00c8483: sqlite_schema.sql (tables, then indexes) and the ledger
-- exported after Drizzle actually migrated an empty SQLite DB through 0013.
-- Keep this independent of the service's schema creation and migration code.
CREATE TABLE "__drizzle_migrations" (
				id SERIAL PRIMARY KEY,
				hash text NOT NULL,
				created_at numeric
			);
CREATE TABLE `favorites` (
	`rom_id` text NOT NULL,
	`user_id` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL
);
CREATE TABLE `game_collection_roms` (
	`collection_id` text NOT NULL,
	`rom_id` text NOT NULL,
	PRIMARY KEY(`collection_id`, `rom_id`),
	FOREIGN KEY (`collection_id`) REFERENCES `game_collections`(`id`) ON UPDATE no action ON DELETE cascade
);
CREATE TABLE `game_collections` (
	`name` text NOT NULL,
	`name_key` text NOT NULL,
	`user_id` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL
);
CREATE TABLE `in_game_saves` (
	`core` text NOT NULL,
	`data` text NOT NULL,
	`rom_id` text NOT NULL,
	`source` text NOT NULL,
	`user_id` text NOT NULL,
	`version` text NOT NULL,
	PRIMARY KEY(`user_id`, `rom_id`, `core`, `source`)
);
CREATE TABLE `launch_records` (
	`core` text NOT NULL,
	`platform` text NOT NULL,
	`rom_id` text NOT NULL,
	`user_id` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL
);
CREATE TABLE `mounted_library_settings` (
  `id` integer PRIMARY KEY NOT NULL,
  `automatic_metadata` integer NOT NULL,
  `scan_interval_seconds` integer NOT NULL,
  `updated_at` integer NOT NULL
);
CREATE TABLE `oidc_identities` (
	`issuer` text NOT NULL,
	`subject` text NOT NULL,
	`user_id` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL
);
CREATE TABLE `rom_core_preferences` (
	`core` text NOT NULL,
	`rom_id` text NOT NULL,
	`user_id` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL
);
CREATE TABLE "roms" (
	`file_name` text NOT NULL,
	`game_boxart_file_ids` text,
	`game_description` text,
	`game_developer` text,
	`game_genres` text,
	`game_name` text,
	`game_players` integer,
	`game_publisher` text,
	`game_rating` integer,
	`game_release_date` integer,
	`game_release_year` integer,
	`game_thumbnail_file_ids` text,
	`launchbox_game_id` integer,
	`libretro_game_id` text,
	`platform` text NOT NULL,
	`raw_game_metadata` text,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL,
	`file_id` text NOT NULL,
	`user_id` text,
	`mounted_source` text
);
CREATE TABLE `sessions` (
	`expires_at` integer NOT NULL,
	`ip` text,
	`last_activity_at` integer NOT NULL,
	`token` text NOT NULL,
	`user_agent` text,
	`user_id` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL
, `authentication_method` text DEFAULT 'password' NOT NULL);
CREATE TABLE `states` (
	`core` text NOT NULL,
	`platform` text NOT NULL,
	`rom_id` text NOT NULL,
	`thumbnail_file_id` text NOT NULL,
	`type` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL,
	`file_id` text NOT NULL,
	`user_id` text NOT NULL
, `playlist` text);
CREATE TABLE `user_preferences` (
	`emulator` text,
	`input` text,
	`ui` text,
	`user` text,
	`user_id` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL
);
CREATE TABLE "users" (
	`library_mode` integer DEFAULT 0 NOT NULL,
	`password_hash` text,
	`registration_ip` text,
	`registration_user_agent` text,
	`username` text NOT NULL,
	`created_at` integer NOT NULL,
	`id` text PRIMARY KEY NOT NULL,
	`status` integer DEFAULT 1 NOT NULL,
	`updated_at` integer NOT NULL
);
CREATE UNIQUE INDEX `idx_favorites_user_rom` ON `favorites` (`user_id`,`rom_id`);
CREATE INDEX `idx_favorites_user_rom_status` ON `favorites` (`user_id`,`rom_id`,`status`);
CREATE INDEX `idx_favorites_user_status_created` ON `favorites` (`user_id`,`status`,`created_at`);
CREATE UNIQUE INDEX `idx_game_collections_user_name` ON `game_collections` (`user_id`,`name_key`) WHERE "game_collections"."status" = 1;
CREATE INDEX `idx_launch_records_user_status_platform` ON `launch_records` (`user_id`,`status`,`platform`,`created_at`);
CREATE UNIQUE INDEX `idx_oidc_identities_issuer_subject` ON `oidc_identities` (`issuer`,`subject`);
CREATE UNIQUE INDEX `idx_oidc_identities_user` ON `oidc_identities` (`user_id`);
CREATE UNIQUE INDEX `idx_rom_core_preferences_user_rom` ON `rom_core_preferences` (`user_id`,`rom_id`);
CREATE INDEX `idx_roms_file_status` ON `roms` (`file_id`,`status`);
CREATE UNIQUE INDEX `idx_roms_mounted_file` ON `roms` (`file_id`) WHERE "roms"."user_id" IS NULL;
CREATE INDEX `idx_roms_user_platform_filename` ON `roms` (`user_id`,`platform`,`file_name`);
CREATE INDEX `idx_roms_user_status_created` ON `roms` (`user_id`,`status`,`created_at`);
CREATE INDEX `idx_roms_user_status_name` ON `roms` (`user_id`,`status`,`file_name`);
CREATE INDEX `idx_roms_user_status_platform` ON `roms` (`user_id`,`status`,`platform`);
CREATE INDEX `idx_roms_user_status_released` ON `roms` (`user_id`,`status`,`game_release_date`);
CREATE INDEX `idx_sessions_user` ON `sessions` (`user_id`,`status`);
CREATE INDEX `idx_states_rom_status` ON `states` (`rom_id`,`status`,`created_at`);
CREATE INDEX `idx_states_user_rom_status_type` ON `states` (`user_id`,`rom_id`,`status`,`type`);
CREATE INDEX `idx_states_user_status` ON `states` (`user_id`,`status`);
CREATE INDEX `idx_user_preferences` ON `user_preferences` (`user_id`);
CREATE INDEX `idx_users_username` ON `users` (`username`);
CREATE UNIQUE INDEX `sessions_token_unique` ON `sessions` (`token`);
INSERT INTO __drizzle_migrations (hash,created_at) VALUES
  ('1115b0c081c79d947e432891a1e3c6c71ca9872b4e6eacbb9c0e207e9f5971bc',1752829074915),
  ('5f5544bcba47908eabb0e89a9c6a303fda5f3345f9bcaeff8cefff967ce44810',1763347854118),
  ('0fb0dbbd9f147a17adeeb58ff1465bf1926614a84e8a90c23e34a8b2ef8415f3',1766861022234),
  ('a088ecde4f3f0d5926f3c764b3f71a5d73e7945d4accf7288ddb3dd7fae55d33',1768741300820),
  ('4a862a681f075591a02ac5ac5f774f7fd27bad8ac50a5e89d5d50f37d05ee0c7',1770549685720),
  ('b2696437da07e12c50bc718055f65801f1dafb24ac452d4a75e8b72d28129fff',1774451081555),
  ('7155003498b67673106612013b2b5e4c1bb0bc80dd2ba3332eafcc7005fe1d55',1781540233996),
  ('e0ba92a4b3e7de59b44effad1c9954bc093a0184678401da5107fe0330088f71',1787036286313),
  ('f083ca77b7b42342f96d78fb6b56f82a9c601fceb64ded09ef19b8dcc7308abc',1794456655030),
  ('5e56e4dcdc96005dc1a69bdf00d64da591cad05fbe334aab95e52563087b34dc',1794530143000),
  ('f0fefd114a03c80d4e55b6bc15ddcb6c89821acfb46a9c1ba5be09c4149277c9',1795219989269),
  ('0ad7e36c34f48545d4088c1bf896a4292fe12192a6b651570baa71024aea5936',1795225226934),
  ('d44970d8e599288913360ae87da5290e8e5e3a78b952a927523af9db8b598e40',1795242548165),
  ('b4bc06e1886ff84af9d559fbe31f25853b7752606a0f1082f6316f958e65211a',1795283561026);
