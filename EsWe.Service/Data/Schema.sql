CREATE TABLE "__drizzle_migrations" (
    id SERIAL PRIMARY KEY,
    hash text NOT NULL,
    created_at numeric
);

-- One snapshot watermark lets RetroAssembly open a new database without replaying its migrations.
INSERT INTO "__drizzle_migrations" (hash, created_at) VALUES ('es-we-snapshot', 1795283561026);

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
CREATE INDEX `idx_launch_records_user_status_platform` ON `launch_records` (`user_id`,`status`,`platform`,`created_at`);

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
    `updated_at` integer NOT NULL,
    `authentication_method` text DEFAULT 'password' NOT NULL
);
CREATE UNIQUE INDEX `sessions_token_unique` ON `sessions` (`token`);
CREATE INDEX `idx_sessions_user` ON `sessions` (`user_id`,`status`);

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
    `user_id` text NOT NULL,
    `playlist` text
);
CREATE INDEX `idx_states_rom_status` ON `states` (`rom_id`,`status`,`created_at`);
CREATE INDEX `idx_states_user_status` ON `states` (`user_id`,`status`);
CREATE INDEX `idx_states_user_rom_status_type` ON `states` (`user_id`,`rom_id`,`status`,`type`);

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
CREATE INDEX `idx_user_preferences` ON `user_preferences` (`user_id`);

CREATE TABLE `favorites` (
    `rom_id` text NOT NULL,
    `user_id` text NOT NULL,
    `created_at` integer NOT NULL,
    `id` text PRIMARY KEY NOT NULL,
    `status` integer DEFAULT 1 NOT NULL,
    `updated_at` integer NOT NULL
);
CREATE UNIQUE INDEX `idx_favorites_user_rom` ON `favorites` (`user_id`,`rom_id`);
CREATE INDEX `idx_favorites_user_status_created` ON `favorites` (`user_id`,`status`,`created_at`);
CREATE INDEX `idx_favorites_user_rom_status` ON `favorites` (`user_id`,`rom_id`,`status`);

CREATE TABLE `oidc_identities` (
    `issuer` text NOT NULL,
    `subject` text NOT NULL,
    `user_id` text NOT NULL,
    `created_at` integer NOT NULL,
    `id` text PRIMARY KEY NOT NULL,
    `status` integer DEFAULT 1 NOT NULL,
    `updated_at` integer NOT NULL
);
CREATE UNIQUE INDEX `idx_oidc_identities_issuer_subject` ON `oidc_identities` (`issuer`,`subject`);
CREATE UNIQUE INDEX `idx_oidc_identities_user` ON `oidc_identities` (`user_id`);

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
CREATE INDEX `idx_users_username` ON `users` (`username`);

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
CREATE INDEX `idx_roms_user_status_platform` ON `roms` (`user_id`,`status`,`platform`);
CREATE INDEX `idx_roms_user_status_created` ON `roms` (`user_id`,`status`,`created_at`);
CREATE INDEX `idx_roms_user_status_released` ON `roms` (`user_id`,`status`,`game_release_date`);
CREATE INDEX `idx_roms_user_status_name` ON `roms` (`user_id`,`status`,`file_name`);
CREATE INDEX `idx_roms_file_status` ON `roms` (`file_id`,`status`);
CREATE INDEX `idx_roms_user_platform_filename` ON `roms` (`user_id`,`platform`,`file_name`);
CREATE UNIQUE INDEX `idx_roms_mounted_file` ON `roms` (`file_id`) WHERE "roms"."user_id" IS NULL;

CREATE TABLE `mounted_library_settings` (
    `id` integer PRIMARY KEY NOT NULL,
    `automatic_metadata` integer NOT NULL,
    `scan_interval_seconds` integer NOT NULL,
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
CREATE UNIQUE INDEX `idx_rom_core_preferences_user_rom` ON `rom_core_preferences` (`user_id`,`rom_id`);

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
CREATE UNIQUE INDEX `idx_game_collections_user_name` ON `game_collections` (`user_id`,`name_key`) WHERE "game_collections"."status" = 1;

CREATE TABLE `in_game_saves` (
    `core` text NOT NULL,
    `data` text NOT NULL,
    `rom_id` text NOT NULL,
    `source` text NOT NULL,
    `user_id` text NOT NULL,
    `version` text NOT NULL,
    PRIMARY KEY(`user_id`, `rom_id`, `core`, `source`)
);
