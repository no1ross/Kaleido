namespace Kaleido.Queryable;

/// <summary>
/// Stable Queryable codes (<c>qry_</c> prefix) for startup registration errors and request
/// validation failures. Startup codes stop the host and never reach a response (<see cref="KaleidoConfigurationException"/>);
/// validation codes are wire-safe and appear in 400 response bodies (<see cref="KaleidoValidationException"/>).
/// </summary>
public static class QueryableErrorCodes
{
    // Startup registration

    /// <summary>
    /// A query source or view is missing its required attribute ([QuerySource] or [QueryView]),
    /// or the attribute has an empty DisplayName or Description.
    /// </summary>
    public const string MissingAttribute = "qry_missing_attribute";

    /// <summary>A query view references a source that is not a registered local query source.</summary>
    public const string MissingSource = "qry_missing_source";

    /// <summary>
    /// Duplicate names were detected: two query sources share a type name, or two views of the
    /// same source share a type name.
    /// </summary>
    public const string DuplicateRegistration = "qry_duplicate_registration";

    /// <summary>
    /// A query source or view registration is structurally invalid (e.g. both sync and async
    /// shapes, more than one source/view interface, both a source and a view, a bad default sort
    /// field, a [Filterable] operator that does not apply to the field's type, or a failing TypeFilter).
    /// </summary>
    public const string InvalidRegistration = "qry_invalid_registration";

    // Request validation

    /// <summary>The requested query source is not published by this service.</summary>
    public const string SourceNotFound = "qry_source_not_found";

    /// <summary>The requested query view is not published for the selected source.</summary>
    public const string ViewNotFound = "qry_view_not_found";

    /// <summary>The authenticated caller does not meet this source or view's declared access requirements.</summary>
    public const string AccessDenied = "qry_access_denied";

    /// <summary>A filter or sort references a field ID not declared by the Registry V1 query context.</summary>
    public const string InvalidField = "qry_invalid_field";

    /// <summary>
    /// A filter condition uses an operator the field does not support, or one that is not a filter
    /// operator at all (an unknown name, or an undefined number).
    /// </summary>
    public const string UnsupportedOperator = "qry_unsupported_operator";

    /// <summary>
    /// A filter group's logical operator is not <c>and</c> or <c>or</c> (an unknown name, or an
    /// undefined number) (#519).
    /// </summary>
    public const string InvalidLogicalOperator = "qry_invalid_logical_operator";

    /// <summary>
    /// A sort clause's direction is not <c>ascending</c> or <c>descending</c> (an unknown name, or an
    /// undefined number) (#519).
    /// </summary>
    public const string InvalidSortDirection = "qry_invalid_sort_direction";

    /// <summary>A filter condition references a field that is not marked as filterable.</summary>
    public const string FieldNotFilterable = "qry_field_not_filterable";

    /// <summary>A sort clause references a field that is not marked as sortable.</summary>
    public const string FieldNotSortable = "qry_field_not_sortable";

    /// <summary>The requested page size is invalid or exceeds the maximum allowed size.</summary>
    public const string InvalidPageSize = "qry_invalid_page_size";

    /// <summary>The requested page offset is negative.</summary>
    public const string InvalidPageOffset = "qry_invalid_page_offset";

    /// <summary>A search field uses a match mode not supported by the field.</summary>
    public const string UnsupportedMatchMode = "qry_unsupported_match_mode";

    /// <summary>A required named query parameter is missing from the request.</summary>
    public const string MissingParameter = "qry_missing_parameter";

    /// <summary>A search text was provided but no searchable fields are defined on the query context.</summary>
    public const string FieldNotSearchable = "qry_field_not_searchable";

    /// <summary>The same field appears more than once in the sort clause.</summary>
    public const string DuplicateSortField = "qry_duplicate_sort_field";

    /// <summary>A page request was made but the query context does not support paging.</summary>
    public const string PagingNotSupported = "qry_paging_not_supported";

    /// <summary>A filter node is structurally invalid (e.g. both Condition and Group set, or neither).</summary>
    public const string InvalidFilterNode = "qry_invalid_filter_node";

    /// <summary>A filter group contains no child expressions.</summary>
    public const string EmptyFilterGroup = "qry_empty_filter_group";

    /// <summary>The filter expression exceeds the maximum allowed nesting depth.</summary>
    public const string FilterDepthExceeded = "qry_filter_depth_exceeded";

    /// <summary>A filter value has a CLR type not supported by the Queryable transport layer.</summary>
    public const string UnsupportedRuntimeType = "qry_unsupported_runtime_type";

    /// <summary>A filter condition is missing its field name.</summary>
    public const string MissingFilterField = "qry_missing_filter_field";

    /// <summary>A filter value cannot be converted to the field's declared type.</summary>
    public const string InvalidFilterValue = "qry_invalid_filter_value";

    /// <summary>A supplied query parameter violates its Registry V1 nullability or value schema.</summary>
    public const string InvalidParameterValue = "qry_invalid_parameter_value";
}
