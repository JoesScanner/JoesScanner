<?php
/** Directory presentation. The shortcodes use the same queries and write handlers as standalone pages. */
defined( 'ABSPATH' ) || exit;

function joes_scanner_auth_dir_shortcodes() {
    return array(
        'browse' => 'joes_scanner_server_directory',
        'mine'   => 'joes_scanner_my_servers',
        'add'    => 'joes_scanner_server_submit',
    );
}

function joes_scanner_auth_dir_assets() {
    $plugin = dirname( __DIR__ ) . '/joes-scanner-auth.php';
    wp_enqueue_style( 'joes-directory', plugins_url( 'assets/directory.css', $plugin ), array(), 'd05c36a4ba7d' );
    wp_enqueue_script( 'joes-directory', plugins_url( 'assets/directory.js', $plugin ), array(), '9b8e889e5e38', true );
}

add_action( 'wp_enqueue_scripts', static function () {
    $post = get_queried_object();
    if ( $post instanceof WP_Post ) {
        foreach ( joes_scanner_auth_dir_shortcodes() as $tag ) {
            if ( has_shortcode( $post->post_content, $tag ) ) {
                joes_scanner_auth_dir_assets();
                break;
            }
        }
    }
} );

// Run before block rendering, wpautop and do_shortcode. Keep surrounding page content intact.
add_filter( 'the_content', static function ( $content ) {
    if ( ! is_singular() || strpos( $content, '[joes_scanner_' ) === false ) {
        return $content;
    }
    $shortcodes = joes_scanner_auth_dir_shortcodes();
    $pattern = '/' . get_shortcode_regex( array_values( $shortcodes ) ) . '/s';
    preg_match_all( $pattern, $content, $matches, PREG_SET_ORDER );
    $present = array();
    foreach ( $matches as $match ) {
        if ( $match[1] !== '[' || $match[6] !== ']' ) {
            $present[] = $match[2];
        }
    }
    $tags = array_intersect( $shortcodes, $present );
    if ( count( $tags ) < 2 ) {
        return $content;
    }
    $first = true;
    return preg_replace_callback( $pattern, static function ( $match ) use ( &$first, $tags ) {
        if ( $match[1] === '[' && $match[6] === ']' ) {
            return $match[0];
        }
        if ( $first ) {
            $first = false;
            return '[joes_scanner_directory_views views="' . implode( ',', array_keys( $tags ) ) . '"]';
        }
        return '';
    }, $content );
}, 8 );

add_shortcode( 'joes_scanner_directory_views', static function ( $attributes ) {
    $labels = array( 'browse' => 'Browse Servers', 'mine' => 'My Servers', 'add' => 'Add Server' );
    $views = array_intersect_key( $labels, array_flip( explode( ',', $attributes['views'] ?? '' ) ) );
    if ( ! $views ) {
        return '';
    }
    $prefill = joes_scanner_auth_dir_prefill();
    $requested = isset( $_GET['directory_view'] ) && is_string( $_GET['directory_view'] ) ? sanitize_key( $_GET['directory_view'] ) : '';
    $view = isset( $views[$requested] ) ? $requested : ( $prefill && isset( $views['add'] ) ? 'add' : array_key_first( $views ) );
    $html = '<div class="js-directory"><nav class="jd-nav" aria-label="Server Directory">';
    foreach ( $views as $key => $label ) {
        $url = add_query_arg( array( 'directory_view' => $key ) + ( $key === 'browse' ? array() : $prefill ), get_permalink() );
        $html .= '<a href="' . esc_url( $url ) . '"' . ( $view === $key ? ' aria-current="page"' : '' ) . '>' . esc_html( $label ) . '</a>';
    }
    $html .= '</nav>';
    if ( $view === 'mine' ) {
        $html .= joes_scanner_auth_dir_owner_panel( ! isset( $views['add'] ) );
    } elseif ( $view === 'add' ) {
        $html .= joes_scanner_auth_shortcode_server_submit();
    } else {
        $html .= joes_scanner_auth_shortcode_public_directory();
    }
    return $html . '</div>';
} );

function joes_scanner_auth_dir_render_public_list( array $rows ) {
    $html = '<ul class="jd-cards">';
    foreach ( $rows as $row ) {
        $url = joes_scanner_auth_dir_url( $row->server_url );
        $info = joes_scanner_auth_dir_url( $row->info_url ?? '' );
        $coverage = array_unique( array_filter( array( $row->area_label ?? '', $row->map_anchor ?? '' ) ) );
        $name = esc_html( $row->server_name );
        $html .= '<li><h3>' . $name . '</h3>';
        if ( $coverage ) {
            $html .= '<p class="jd-coverage">' . esc_html( implode( ' Â· ', $coverage ) ) . '</p>';
        }
        if ( ! empty( $row->description ) ) {
            $html .= '<p>' . esc_html( $row->description ) . '</p>';
        }
        $html .= '<div class="jd-actions">';
        if ( $url ) {
            $html .= '<a href="' . esc_url( $url ) . '" aria-label="Open recorder for ' . esc_attr( $row->server_name ) . '">Open recorder</a>';
        }
        if ( $info ) {
            $html .= '<a href="' . esc_url( $info ) . '" aria-label="Server information for ' . esc_attr( $row->server_name ) . '">Server information</a>';
        }
        $html .= '</div></li>';
    }
    return $html . '</ul>';
}

function joes_scanner_auth_shortcode_public_directory() {
    $search = isset( $_GET['directory_search'] ) && is_string( $_GET['directory_search'] )
        ? sanitize_text_field( wp_unslash( $_GET['directory_search'] ) ) : '';
    $rows = joes_scanner_auth_dir_public_rows( $search, true );
    $action = get_permalink();
    $count = count( $rows );
    $page_field = get_option( 'permalink_structure' ) ? '' : '<input type="hidden" name="page_id" value="' . (int) get_queried_object_id() . '">';
    $html = '<section class="js-directory jd-browse"><h2>Browse Servers</h2><form class="jd-search" role="search" method="get" action="' . esc_url( $action ) . '">' . $page_field
        . '<label>Search public servers<input type="search" name="directory_search" placeholder="Server name or service area" value="' . esc_attr( $search ) . '"></label>'
        . '<button type="submit">Search</button></form>';
    if ( $count ) {
        $html .= '<p class="jd-count">' . esc_html( sprintf( _n( '%d public server', '%d public servers', $count ), $count ) ) . '</p>' . joes_scanner_auth_dir_render_public_list( $rows );
    } else {
        $html .= $search === '' ? '<p class="jd-empty">There are no public servers yet.</p>' : '<p class="jd-empty">No public servers match your search. Try another name or service area.</p>';
    }
    if ( $search !== '' ) {
        $html .= '<p><a href="' . esc_url( $action ) . '">Clear search</a></p>';
    }
    return $html . '</section>';
}

/** Redisplay a validated actor's correctable submission without storing it in a URL, cache or session. */
function joes_scanner_auth_dir_save_error( WP_Error $error, $actor ) {
    $status = $error->get_error_data()['status'] ?? 503;
    if ( ! in_array( $status, array( 400, 409 ), true ) || ! $actor ) {
        joes_scanner_auth_dir_form_error( $error );
    }
    $id = joes_scanner_auth_dir_post_id( 'id' );
    $row = $id ? joes_scanner_auth_dir_row( $id, $actor ) : null;
    if ( $id && ( ! $row || (int) $row->directory_version !== joes_scanner_auth_dir_post_id( 'directory_version' ) || $row->status === 'suspended' ) ) {
        joes_scanner_auth_dir_form_error( $error );
    }
    $retry = array( 'audience' => array() );
    foreach ( array( 'server_name', 'map_anchor', 'area_label', 'description' ) as $name ) {
        $raw = joes_scanner_auth_dir_post_string( $name );
        $safe = ! preg_match( '#https?://[^\s<>]*(?:@|\?)[^\s<>]*#i', $raw );
        $retry[$name] = $safe ? ( $name === 'description' ? sanitize_textarea_field( $raw ) : sanitize_text_field( $raw ) ) : '';
    }
    foreach ( array( 'server_url', 'info_url' ) as $name ) {
        $retry[$name] = joes_scanner_auth_dir_handoff_address( joes_scanner_auth_dir_post_string( $name ) );
    }
    foreach ( array( 'requires_scanner_login', 'requires_firewall_auth' ) as $name ) {
        $retry[$name] = (int) ( joes_scanner_auth_dir_post_string( $name ) === '1' );
    }
    $visibility = joes_scanner_auth_dir_post_string( 'visibility' );
    $retry['visibility'] = in_array( $visibility, array( 'public', 'private', 'restricted' ), true ) ? $visibility : 'private';
    $page = joes_scanner_auth_dir_my_servers_page( (int) get_option( 'joes_scanner_my_servers_page_id' ) );
    $return = wp_get_referer() ?: ( $page ? get_permalink( $page ) : home_url( '/' ) );
    status_header( $status );
    header( 'Content-Type: text/html; charset=UTF-8' );
    joes_scanner_auth_dir_assets();
    ?>
<!doctype html><html <?php language_attributes(); ?>><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Review your listing â€” Server Directory</title><?php
    wp_enqueue_global_styles();
    wp_print_styles( array( 'global-styles', 'joes-directory' ) );
    if ( function_exists( 'wp_print_font_faces' ) ) {
        wp_print_font_faces();
    }
    ?></head>
<body class="jd-correction"><header class="jd-correction-head"><div><strong><?php echo esc_html( get_bloginfo( "name" ) ); ?></strong><span>Server Directory</span></div></header><main class="js-directory"><p><a href="<?php echo esc_url( $return ); ?>">Return to Server Directory</a></p>
<h1>Review your listing</h1><p role="alert" tabindex="-1" autofocus><?php echo esc_html( $error->get_error_message() ); ?></p>
<?php echo joes_scanner_auth_dir_listing_form( $row, $retry, $return ); ?>
</main><?php wp_print_scripts( 'joes-directory' ); ?></body></html>
    <?php
    exit;
}
