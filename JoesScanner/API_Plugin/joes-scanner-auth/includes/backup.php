<?php
// All operations share the same inode on the persistent uploads filesystem.
// Never unlink the lock file: a waiting worker could otherwise lock an old inode.
function joes_scanner_auth_with_backup_lock( $operation ) {
    $dir = joes_scanner_auth_ensure_backup_dir();
    if ( is_wp_error( $dir ) ) {
        return $dir;
    }
    $lock = @fopen( $dir . '/.backup.lock', 'c+b' );
    if ( ! $lock ) {
        return new WP_Error( 'backup_lock', 'Cannot open the backup lock.' );
    }
    try {
        if ( ! flock( $lock, LOCK_EX | LOCK_NB ) ) {
            return new WP_Error( 'backup_busy', 'A backup operation is in progress.' );
        }
        // Only the lock owner can have an active partial. SIGKILL releases flock.
        foreach ( array( '.jsauth-export.partial', '.jsauth-upload.partial' ) as $entry ) {
            $partial = $dir . '/' . $entry;
            if ( file_exists( $partial ) && ! @unlink( $partial ) ) {
                throw new RuntimeException( 'partial_cleanup' );
            }
        }
        return $operation( $dir );
    } catch ( Throwable $error ) {
        // Exception messages from database drivers can include row contents.
        $reason = in_array( $error->getMessage(), array( 'incomplete_dump', 'integrity', 'target_packet_limit', 'restore_warning', 'empty_dump', 'partial_cleanup' ), true )
            ? $error->getMessage() : 'operation';
        error_log( 'JoesScanner backup operation failed reason=' . $reason );
        return new WP_Error( 'backup_failed', 'The backup operation failed.' );
    } finally {
        fclose( $lock );
    }
}

function joes_scanner_auth_create_backup_file( $prefix = 'joes-scanner-auth-backup' ) {
    return joes_scanner_auth_with_backup_lock( static function ( $dir ) use ( $prefix ) {
        return joes_scanner_auth_export_locked( $dir, $prefix );
    } );
}

function joes_scanner_auth_backup_query( $db, $sql ) {
    $result = @$db->query( $sql );
    if ( false === $result ) {
        throw new RuntimeException( 'database_read' );
    }
    return $result;
}

function joes_scanner_auth_backup_ident( $name ) {
    return '`' . str_replace( '`', '``', $name ) . '`';
}

function joes_scanner_auth_backup_write( $file, $data ) {
    for ( $offset = 0, $size = strlen( $data ); $offset < $size; $offset += $written ) {
        $written = @fwrite( $file, substr( $data, $offset, 65536 ) );
        if ( false === $written || 0 === $written ) {
            throw new RuntimeException( 'file_write' );
        }
    }
}

function joes_scanner_auth_export_locked( $dir, $prefix, $scheduled_name = null ) {
    global $wpdb;
    $run = wp_generate_uuid4();
    $name = $scheduled_name ?? sanitize_key( $prefix ) . '-' . gmdate( 'Ymd-His' ) . '-' . $run . '.sql';
    $partial = $dir . '/.jsauth-export.partial';
    $file = @fopen( $partial, 'xb' );
    if ( ! $file ) {
        return new WP_Error( 'backup_write', 'Cannot create temporary backup.' );
    }
    $db = $wpdb->dbh;
    $transaction = false;
    $phase = 'snapshot';
    $required_packet = 131072; // Maximum ordinary INSERT batch plus protocol overhead.
    try {
        if ( ! chmod( $partial, 0600 ) ) {
            throw new RuntimeException( 'permissions' );
        }
        @set_time_limit( 0 );
        error_log( "JoesScanner backup started run=$run" );
        // Use one native connection: wpdb may reconnect and retry after session loss.
        joes_scanner_auth_backup_query( $db, 'SET TRANSACTION ISOLATION LEVEL REPEATABLE READ' );
        joes_scanner_auth_backup_query( $db, 'START TRANSACTION WITH CONSISTENT SNAPSHOT, READ ONLY' );
        $transaction = true;
        $tables = joes_scanner_auth_backup_table_names();
        $identifiers = array_map( 'joes_scanner_auth_backup_ident', $tables );
        // Hold shared metadata locks on all eight schemas until the snapshot ends.
        joes_scanner_auth_backup_query( $db, 'SELECT 1 FROM ' . implode( ',', $identifiers ) . ' LIMIT 0' )->free();
        joes_scanner_auth_backup_write( $file, "# JoesScanner Auth SQL backup v2\nSET FOREIGN_KEY_CHECKS=0;\nSET SQL_MODE='STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO';\n" );
        foreach ( $tables as $index => $table ) {
            $phase = 'table_' . ( $index + 1 );
            $required_packet = max( $required_packet, joes_scanner_auth_export_table( $file, $db, $table, $run, $index + 1 ) );
        }
        joes_scanner_auth_backup_query( $db, 'COMMIT' );
        $transaction = false;
        $phase = 'publish';
        joes_scanner_auth_backup_write( $file, "SET FOREIGN_KEY_CHECKS=1;\n" );
        if ( ! fflush( $file ) ) {
            throw new RuntimeException( 'file_flush' );
        }
        $digest = hash_file( 'sha256', $partial );
        if ( false === $digest ) {
            throw new RuntimeException( 'file_hash' );
        }
        joes_scanner_auth_backup_write( $file, sprintf( "# JSAUTH-END %010d %s\n", $required_packet, $digest ) );
        if ( ! fflush( $file ) || ( function_exists( 'fsync' ) && ! fsync( $file ) ) ) {
            throw new RuntimeException( 'file_flush' );
        }
        if ( ! fclose( $file ) ) {
            throw new RuntimeException( 'file_close' );
        }
        $file = null;
        $target = $dir . '/' . $name;
        if ( file_exists( $target ) || ! rename( $partial, $target ) ) {
            throw new RuntimeException( 'file_publish' );
        }
        error_log( "JoesScanner backup completed run=$run bytes=" . filesize( $target ) );
        return $name;
    } catch ( Throwable $error ) {
        $reason = 'runtime';
        if ( $error instanceof mysqli_sql_exception ) {
            $reason = 'database_' . (int) $error->getCode();
        } elseif ( in_array( $error->getMessage(), array( 'database_read','permissions','nontransactional_table',
            'unsupported_generated_column','unsupported_primary_key','overlong_primary_key','incomplete_field',
            'file_write','file_flush','file_hash','file_close','file_publish' ), true ) ) {
            $reason = $error->getMessage();
        }
        error_log( "JoesScanner backup failed run=$run phase=$phase reason=$reason" );
        return new WP_Error( 'backup_failed', 'Backup could not be completed.' );
    } finally {
        if ( is_resource( $file ) ) {
            fclose( $file );
        }
        if ( file_exists( $partial ) ) {
            @unlink( $partial );
        }
        if ( $transaction ) {
            try {
                $db->rollback();
            } catch ( Throwable $ignored ) {
                // A lost connection has already released its transaction.
            }
        }
    }
}

function joes_scanner_auth_export_table( $file, $db, $name, $run, $number ) {
    $table = joes_scanner_auth_backup_ident( $name );
    $ddl = joes_scanner_auth_backup_query( $db, "SHOW CREATE TABLE $table" )->fetch_row()[1];
    if ( ! preg_match( '/\) ENGINE=InnoDB\b/i', $ddl ) ) {
        throw new RuntimeException( 'nontransactional_table' );
    }
    $columns = joes_scanner_auth_backup_query( $db, "SHOW FULL COLUMNS FROM $table" )->fetch_all( MYSQLI_ASSOC );
    $fields = $projection = $keys = $numeric = array();
    foreach ( $columns as $i => $column ) {
        $field = joes_scanner_auth_backup_ident( $column['Field'] );
        if ( preg_match( '/(?:VIRTUAL|STORED) GENERATED/i', $column['Extra'] ) ) {
            throw new RuntimeException( 'unsupported_generated_column' );
        }
        $fields[] = $field;
        $numeric[] = preg_match( '/^(?:tinyint|smallint|mediumint|int|bigint|decimal|float|double|year)\b/i', $column['Type'] );
        // Return a length and at most 1024 bytes per column per row, even for LONGTEXT.
        $binary = "CAST($field AS BINARY)";
        $projection[] = "OCTET_LENGTH($binary)";
        $projection[] = "LEFT($binary,1024)";
        if ( 'PRI' === $column['Key'] ) {
            $keys[] = $i;
        }
    }
    if ( count( $keys ) !== 1 ) {
        throw new RuntimeException( 'unsupported_primary_key' );
    }
    $key_index = $keys[0];
    $key = $fields[ $key_index ];
    $select = 'SELECT ' . implode( ',', $projection ) . " FROM $table";
    $head = "INSERT INTO $table (" . implode( ',', $fields ) . ") VALUES\n";
    joes_scanner_auth_backup_write( $file, "DROP TABLE IF EXISTS $table;\n$ddl;\n" );
    $where = '';
    $required_packet = strlen( $ddl ) + 1024;
    $rows = 0;
    do {
        $page = joes_scanner_auth_backup_query( $db, "$select $where ORDER BY $key LIMIT 64" )->fetch_all( MYSQLI_NUM );
        $batch = '';
        foreach ( $page as $row ) {
            $key_value = $row[ 2 * $key_index + 1 ];
            if ( (int) $row[ 2 * $key_index ] !== strlen( $key_value ) ) {
                throw new RuntimeException( 'overlong_primary_key' );
            }
            // A quoted connection-charset value preserves the indexed column's ordering.
            $cursor = $numeric[ $key_index ] && ctype_digit( $key_value ) ? $key_value : "'" . $db->real_escape_string( $key_value ) . "'";
            $where = "WHERE $key > $cursor";
            $values = array();
            foreach ( $fields as $i => $field ) {
                $length = $row[ 2 * $i ];
                $value = $row[ 2 * $i + 1 ];
                if ( null === $length ) {
                    $values[] = 'NULL';
                } elseif ( (int) $length <= 1024 ) {
                    $values[] = $numeric[ $i ] ? "'" . $db->real_escape_string( $value ) . "'" : "X'" . bin2hex( $value ) . "'";
                } else {
                    // Session variables keep individual restore statements small as well.
                    if ( '' !== $batch ) {
                        joes_scanner_auth_backup_write( $file, $head . $batch . ";\n" );
                        $batch = '';
                    }
                    $required_packet = max( $required_packet, (int) $length + 1024 );
                    $var = '@jsauth_chunk_' . $i;
                    joes_scanner_auth_backup_write( $file, "SET $var=X'';\n" );
                    for ( $start = 1; $start <= $length; $start += 32768 ) {
                        $sql = "SELECT SUBSTRING(CAST($field AS BINARY),$start,32768) FROM $table WHERE $key=$cursor";
                        $part = joes_scanner_auth_backup_query( $db, $sql )->fetch_row()[0];
                        if ( null === $part || strlen( $part ) !== min( 32768, $length - $start + 1 ) ) {
                            throw new RuntimeException( 'incomplete_field' );
                        }
                        joes_scanner_auth_backup_write( $file, "SET $var=CONCAT($var,X'" . bin2hex( $part ) . "');\n" );
                    }
                    $values[] = $var;
                }
            }
            $batch .= ( '' === $batch ? '' : ",\n" ) . '(' . implode( ',', $values ) . ')';
            if ( strlen( $batch ) >= 65536 ) {
                joes_scanner_auth_backup_write( $file, $head . $batch . ";\n" );
                $batch = '';
            }
            ++$rows;
        }
        if ( '' !== $batch ) {
            joes_scanner_auth_backup_write( $file, $head . $batch . ";\n" );
        }
        if ( $rows && 0 === $rows % 65536 && $page ) {
            error_log( "JoesScanner backup progress run=$run table=$number rows=$rows" );
        }
    } while ( count( $page ) === 64 );
    error_log( "JoesScanner backup table complete run=$run table=$number rows=$rows" );
    return $required_packet;
}


// Read the SQL dialect written by both plugin versions. A quoted semicolon,
// escaped quote or a line break inside a value must survive unchanged.
function joes_scanner_auth_backup_statements( $file, $max_packet ) {
    $statement = '';
    $quote = '';
    $escaped = false;
    $comment = false;
    $line_start = true;
    while ( false !== ( $line = fgets( $file, 65537 ) ) ) {
        $newline = str_ends_with( $line, "\n" );
        if ( $line_start && '' === $quote ) {
            $trim = ltrim( $line );
            $comment = str_starts_with( $trim, '#' ) || str_starts_with( $trim, '-- ' );
        }
        $line_start = $newline;
        if ( $comment ) {
            continue;
        }
        $length = strlen( $line );
        for ( $i = 0; $i < $length; ) {
            if ( $escaped ) {
                $statement .= $line[ $i++ ];
                $escaped = false;
                continue;
            }
            $span = strcspn( $line, '' === $quote ? "'\"\x60;" : $quote . '\\', $i );
            $statement .= substr( $line, $i, $span );
            $i += $span;
            if ( $i === $length ) {
                break;
            }
            $char = $line[ $i++ ];
            if ( '' === $quote && ';' === $char ) {
                if ( strlen( $statement ) > $max_packet ) {
                    throw new RuntimeException( 'statement_too_large' );
                }
                if ( '' !== trim( $statement ) ) {
                    yield $statement;
                }
                $statement = '';
                continue;
            }
            $statement .= $char;
            if ( '' === $quote ) {
                $quote = $char;
            } elseif ( '\\' === $char ) {
                $escaped = true;
            } else {
                $quote = '';
            }
        }
        if ( strlen( $statement ) > $max_packet ) {
            throw new RuntimeException( 'statement_too_large' );
        }
    }
    if ( ! feof( $file ) || '' !== $quote || '' !== trim( $statement ) ) {
        throw new RuntimeException( 'incomplete_dump' );
    }
}

// Legacy SQL has no digest. Require the v2 envelope when adopting an interrupted job.
function joes_scanner_auth_verify_dump( $file, $packet_limit = null, $require_v2 = false ) {
    $header = "# JoesScanner Auth SQL backup v2\n";
    $is_v2 = fgets( $file, 128 ) === $header;
    $length = strlen( '# JSAUTH-END ' ) + 10 + 1 + 64 + 1;
    $tail = 0 === fseek( $file, -$length, SEEK_END ) ? fread( $file, $length ) : '';
    if ( $require_v2 || $is_v2 || str_starts_with( $tail, '# JSAUTH-END ' ) ) {
        if ( ! $is_v2 || ! preg_match( '/^# JSAUTH-END ([0-9]{10}) ([a-f0-9]{64})\n$/D', $tail, $footer ) ) {
            throw new RuntimeException( 'incomplete_dump' );
        }
        $body_bytes = ftell( $file ) - $length;
        rewind( $file );
        $hash = hash_init( 'sha256' );
        if ( hash_update_stream( $hash, $file, $body_bytes ) !== $body_bytes || ! hash_equals( $footer[2], hash_final( $hash ) ) ) {
            throw new RuntimeException( 'integrity' );
        }
        if ( null !== $packet_limit && (int) $footer[1] > $packet_limit ) {
            throw new RuntimeException( 'target_packet_limit' );
        }
    }
    rewind( $file );
}

function joes_scanner_auth_restore_locked( $dir, $path ) {
    global $wpdb;
    $file = @fopen( $path, 'rb' );
    if ( ! $file ) {
        return new WP_Error( 'backup_read', 'Cannot open the selected backup.' );
    }
    $db = $wpdb->dbh;
    try {
        $settings = joes_scanner_auth_backup_query( $db, 'SELECT @@SESSION.sql_mode, @@SESSION.foreign_key_checks, @@max_allowed_packet' )->fetch_row();
        joes_scanner_auth_verify_dump( $file, (int) $settings[2] );
        $safe = joes_scanner_auth_export_locked( $dir, 'joes-scanner-auth-pre-restore' );
        if ( is_wp_error( $safe ) ) {
            return $safe;
        }
        $count = 0;
        try {
            foreach ( joes_scanner_auth_backup_statements( $file, (int) $settings[2] ) as $sql ) {
                $result = joes_scanner_auth_backup_query( $db, $sql );
                if ( $result instanceof mysqli_result ) {
                    $result->free();
                }
                if ( $db->warning_count && preg_match( '/^\s*(INSERT|UPDATE|SET\s+@)/i', $sql ) ) {
                    throw new RuntimeException( 'restore_warning' );
                }
                ++$count;
            }
        } finally {
            joes_scanner_auth_backup_query( $db, "SET SESSION sql_mode='" . $db->real_escape_string( $settings[0] ) . "', SESSION foreign_key_checks=" . (int) $settings[1] );
        }
        if ( ! $count ) {
            throw new RuntimeException( 'empty_dump' );
        }
        error_log( 'JoesScanner backup restore completed' );
        return true;
    } finally {
        fclose( $file );
    }
}
