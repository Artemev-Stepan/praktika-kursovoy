CREATE TABLE IF NOT EXISTS Suppliers (
    idSuppliers INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    NameCompani VARCHAR(150) NOT NULL,
    Phone VARCHAR(45) NOT NULL,
    Email VARCHAR(45) NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS fabrics (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    Name VARCHAR(150) NOT NULL,
    Width DECIMAL(8,2) NOT NULL CHECK (Width > 0),
    Length DECIMAL(8,2) NOT NULL CHECK (Length > 0),
    PricePerMeter DECIMAL(10,2) NOT NULL CHECK (PricePerMeter >= 0),
    Quantity DECIMAL(10,2) NOT NULL CHECK (Quantity >= 0),
    Color VARCHAR(50) NOT NULL,
    Suppliers_idSuppliers INT NOT NULL,
    Image MEDIUMBLOB,
    INDEX IX_fabrics_supplier (Suppliers_idSuppliers),
    CONSTRAINT FK_fabrics_supplier FOREIGN KEY (Suppliers_idSuppliers) REFERENCES Suppliers(idSuppliers)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS categories (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    Name VARCHAR(100) NOT NULL,
    fabrics_Id INT NOT NULL,
    INDEX IX_categories_fabric (fabrics_Id),
    INDEX IX_categories_name (Name),
    CONSTRAINT FK_categories_fabric FOREIGN KEY (fabrics_Id) REFERENCES fabrics(Id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS roles (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    Name VARCHAR(50) NOT NULL UNIQUE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS users (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    Login VARCHAR(50) NOT NULL UNIQUE,
    FullName VARCHAR(150) NOT NULL,
    Phone VARCHAR(20) NOT NULL DEFAULT '',
    PasswordHash BINARY(32) NOT NULL,
    PasswordSalt BINARY(16) NOT NULL,
    RoleId INT NOT NULL,
    IsActive TINYINT NOT NULL DEFAULT 1 CHECK (IsActive IN (0,1)),
    CONSTRAINT FK_users_role FOREIGN KEY (RoleId) REFERENCES roles(Id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS sales (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    SaleDate DATETIME NOT NULL,
    CustomerName VARCHAR(150) NOT NULL,
    TotalAmount DECIMAL(12,2) NOT NULL CHECK (TotalAmount >= 0),
    DiscountPercent TINYINT UNSIGNED NOT NULL DEFAULT 0,
    Status VARCHAR(30) NOT NULL CHECK (Status IN ('Новый','Завершён','Отменён')),
    UserId INT NOT NULL,
    INDEX IX_sales_user (UserId),
    CONSTRAINT CK_sales_discount CHECK (DiscountPercent <= 100),
    CONSTRAINT FK_sales_user FOREIGN KEY (UserId) REFERENCES users(Id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS saleitems (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    SaleId INT NOT NULL,
    FabricId INT NOT NULL,
    Meters DECIMAL(8,2) NOT NULL CHECK (Meters > 0),
    PricePerMeter DECIMAL(10,2) NOT NULL CHECK (PricePerMeter >= 0),
    Sum DECIMAL(12,2) NOT NULL CHECK (Sum >= 0),
    INDEX IX_saleitems_sale (SaleId),
    INDEX IX_saleitems_fabric (FabricId),
    CONSTRAINT FK_saleitems_sale FOREIGN KEY (SaleId) REFERENCES sales(Id) ON DELETE CASCADE,
    CONSTRAINT FK_saleitems_fabric FOREIGN KEY (FabricId) REFERENCES fabrics(Id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS AppMetadata (
    `Key` VARCHAR(100) NOT NULL PRIMARY KEY,
    `Value` VARCHAR(100) NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS stockreceipts (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    ReceivedAt DATETIME NOT NULL,
    SupplierName VARCHAR(150) NOT NULL,
    EmployeeName VARCHAR(150) NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS stockreceiptitems (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    ReceiptId INT NOT NULL,
    FabricName VARCHAR(150) NOT NULL,
    Color VARCHAR(50) NOT NULL,
    Meters DECIMAL(10,2) NOT NULL CHECK (Meters > 0),
    UnitCost DECIMAL(10,2) NOT NULL CHECK (UnitCost >= 0),
    INDEX IX_stockreceiptitems_receipt (ReceiptId),
    CONSTRAINT FK_stockreceiptitems_receipt FOREIGN KEY (ReceiptId) REFERENCES stockreceipts(Id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
