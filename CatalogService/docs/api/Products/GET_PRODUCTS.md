# GET /api/v1/products and /api/v1/products/search

Both public routes accept repeated `categoryIds` UUIDs. The existing optional `categoryId` is combined with them. A product matches any supplied ID. Other filters and database pagination still apply. Requests with more than 1000 distinct IDs or an empty GUID return 400 `VAL_INVALID_CATEGORY_FILTER`. A successful response is `PagedData<ProductListItemDto>`.
