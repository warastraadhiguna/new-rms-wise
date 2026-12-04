USE [RMSV2]
GO
/****** Object:  Table [dbo].[tDeletedStok]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tDeletedStok](
	[ID] [int] IDENTITY(1,1) NOT NULL,
	[idStok] [varchar](30) NULL,
	[isSyncronized] [bit] NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tStok]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tStok](
	[idStok] [varchar](20) NOT NULL,
	[tanggalStok] [datetime] NULL,
	[noBarang] [varchar](20) NULL,
	[stok] [float] NULL,
	[hargaBeli] [float] NULL,
	[noUser] [varchar](20) NULL,
	[tglExpired] [date] NULL,
	[note] [varchar](max) NULL,
	[noNota] [varchar](30) NULL,
	[poin] [int] NULL,
	[diskon] [float] NULL,
	[diskon2] [float] NULL,
	[potongan] [float] NULL,
	[ppn] [float] NULL,
	[isSyncronized] [bit] NULL,
	[noShopHolder] [varchar](50) NULL,
 CONSTRAINT [PK_tStok] PRIMARY KEY CLUSTERED 
(
	[idStok] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  StoredProcedure [dbo].[updateStockSourceWhenConverting]    Script Date: 11/19/2026 23:49:47 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE PROCEDURE [dbo].[updateStockSourceWhenConverting]
 @idStok varchar(30),
 @convertedStockValue float
as
DECLARE @newStockValue float
select  @newStockValue = (stok - @convertedStockValue) from tStok where idStok= @idStok

update tStok set stok = @newStockValue where idStok= @idStok
GO
/****** Object:  Table [dbo].[tUser]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tUser](
	[noUser] [varchar](20) NOT NULL,
	[userName] [varchar](50) NULL,
	[passUser] [varchar](50) NULL,
	[namaUser] [varchar](200) NULL,
	[tanggalLahirUser] [date] NULL,
	[tempatLahirUser] [varchar](50) NULL,
	[alamatUser] [varchar](max) NULL,
	[noHpUser] [varchar](20) NULL,
	[tanggalMasuk] [date] NULL,
	[isAktif] [bit] NOT NULL,
	[isAdmin] [bit] NOT NULL,
	[isSubUser] [bit] NULL,
	[isSyncronized] [bit] NULL,
 CONSTRAINT [PK_tUser] PRIMARY KEY CLUSTERED 
(
	[noUser] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tShopHolder]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tShopHolder](
	[noShopHolder] [varchar](20) NOT NULL,
	[isPelanggan] [bit] NULL,
	[namaShopHolder] [varchar](300) NULL,
	[namaPerusahaan] [varchar](200) NULL,
	[alamat] [varchar](max) NULL,
	[email] [varchar](200) NULL,
	[noHp] [varchar](50) NULL,
	[rekening] [varchar](max) NULL,
	[isAktif] [bit] NULL,
	[statusInput] [bit] NULL,
	[point] [int] NULL,
 CONSTRAINT [PK_tShopHolder] PRIMARY KEY CLUSTERED 
(
	[noShopHolder] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tDeletedNota]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tDeletedNota](
	[ID] [int] IDENTITY(1,1) NOT NULL,
	[noNota] [varchar](30) NULL,
	[isSyncronized] [bit] NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tCaraBayarTransaksi]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tCaraBayarTransaksi](
	[noCaraBayar] [smallint] NOT NULL,
	[caraBayarTeks] [varchar](50) NULL,
 CONSTRAINT [PK_tCaraBayarTransaksi] PRIMARY KEY CLUSTERED 
(
	[noCaraBayar] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tNota]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tNota](
	[noNota] [varchar](50) NOT NULL,
	[isPenjualan] [bit] NULL,
	[tanggalNota] [datetime] NULL,
	[diskon] [float] NULL,
	[potongan] [float] NULL,
	[caraBayar] [smallint] NULL,
	[noReferensi] [varchar](200) NULL,
	[totalSebelumDiskon] [float] NULL,
	[keterangan] [varchar](max) NULL,
	[noUser] [varchar](20) NULL,
	[noShopHolder] [varchar](20) NULL,
	[isSelesai] [bit] NULL,
	[tanggalJatuhTempo] [date] NULL,
	[bayar] [float] NULL,
	[kembalian] [float] NULL,
	[ppn] [float] NULL,
	[noNotaReferensi] [varchar](60) NULL,
	[isSyncronized] [bit] NULL,
 CONSTRAINT [PK_tNota] PRIMARY KEY CLUSTERED 
(
	[noNota] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tRetur]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tRetur](
	[noRetur] [int] NOT NULL,
	[noNota] [varchar](50) NOT NULL,
	[noUser] [varchar](20) NULL,
	[tanggalRetur] [date] NULL,
	[noReturGlobal] [varchar](50) NULL,
	[keterangan] [varchar](500) NULL,
	[isTukarUang] [bit] NULL,
	[status] [bit] NULL,
 CONSTRAINT [PK_tRetur_1] PRIMARY KEY CLUSTERED 
(
	[noRetur] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tRincianRetur]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tRincianRetur](
	[noRetur] [int] NULL,
	[noBarang] [varchar](20) NULL,
	[qty] [float] NULL,
	[harga] [float] NULL,
	[alasan] [varchar](500) NULL,
	[hargaBeli] [float] NULL,
	[noSatuan] [int] NULL,
	[tanggalExpiredString] [varchar](50) NULL,
	[idStok] [varchar](50) NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tCicilanHutang]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tCicilanHutang](
	[noNota] [varchar](50) NULL,
	[tanggal] [date] NULL,
	[nilai] [float] NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tNotaTemp]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tNotaTemp](
	[noNota] [varchar](30) NOT NULL,
	[isPenjualan] [bit] NULL,
	[tanggalNota] [datetime] NULL,
	[diskon] [float] NULL,
	[potongan] [float] NULL,
	[caraBayar] [smallint] NULL,
	[noReferensi] [varchar](200) NULL,
	[totalSebelumDiskon] [float] NULL,
	[keterangan] [varchar](max) NULL,
	[noUser] [varchar](20) NULL,
	[noShopHolder] [varchar](20) NULL,
	[isSelesai] [bit] NULL,
	[tanggalJatuhTempo] [date] NULL,
	[bayar] [float] NULL,
	[kembalian] [float] NULL,
	[ppn] [float] NULL,
 CONSTRAINT [PK_tNotaTemp] PRIMARY KEY CLUSTERED 
(
	[noNota] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tNotaOrder]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tNotaOrder](
	[noNota] [varchar](30) NOT NULL,
	[tanggalNota] [datetime] NULL,
	[keterangan] [varchar](max) NULL,
	[noUser] [varchar](20) NULL,
	[noShopHolder] [varchar](20) NULL,
	[noNotaReferensi] [varchar](30) NULL,
	[indeks] [int] IDENTITY(1,1) NOT NULL,
 CONSTRAINT [PK_tNotaOrder] PRIMARY KEY CLUSTERED 
(
	[noNota] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tMerek]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tMerek](
	[noMerek] [int] IDENTITY(1,1) NOT NULL,
	[namaMerek] [varchar](200) NULL,
	[diskon] [float] NULL,
 CONSTRAINT [PK_tMerek] PRIMARY KEY CLUSTERED 
(
	[noMerek] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tKodeUang]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tKodeUang](
	[H1] [varchar](1) NULL,
	[H2] [varchar](1) NULL,
	[H3] [varchar](1) NULL,
	[H4] [varchar](1) NULL,
	[H5] [varchar](1) NULL,
	[H6] [varchar](1) NULL,
	[H7] [varchar](1) NULL,
	[H8] [varchar](1) NULL,
	[H9] [varchar](1) NULL,
	[H0] [varchar](1) NULL,
	[X2] [varchar](1) NULL,
	[X3] [varchar](1) NULL,
	[X4] [varchar](1) NULL,
	[X5] [varchar](1) NULL,
	[X6] [varchar](2) NULL,
	[X7] [varchar](3) NULL,
	[X8] [varchar](4) NULL,
	[X9] [varchar](5) NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tJenisPengeluaran]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tJenisPengeluaran](
	[noJenisPengeluaran] [smallint] IDENTITY(1,1) NOT NULL,
	[jenisPengeluaran] [varchar](200) NULL,
 CONSTRAINT [PK_tJenisPengeluaran] PRIMARY KEY CLUSTERED 
(
	[noJenisPengeluaran] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tJenisKeteranganBatalPenjualan]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[tJenisKeteranganBatalPenjualan](
	[id] [tinyint] IDENTITY(1,1) NOT NULL,
	[keterangan] [nchar](10) NULL,
 CONSTRAINT [PK_tJenisKeteranganBatalPenjualan] PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
/****** Object:  Table [dbo].[tKeteranganBatalPenjualan]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tKeteranganBatalPenjualan](
	[id] [int] IDENTITY(1,1) NOT NULL,
	[idKeterangan] [tinyint] NULL,
	[keterangan] [varchar](max) NULL,
	[noUser] [varchar](20) NULL,
	[tanggal] [datetime] NULL,
 CONSTRAINT [PK_tKeteranganBatalPenjualan] PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tJenisBarang]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tJenisBarang](
	[noJenisBarang] [int] IDENTITY(1,1) NOT NULL,
	[namaJenisBarang] [varchar](200) NULL,
	[lokasiJenisBarang] [varchar](300) NULL,
 CONSTRAINT [PK_tJenisBarang] PRIMARY KEY CLUSTERED 
(
	[noJenisBarang] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tBarang]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tBarang](
	[noBarang] [varchar](20) NOT NULL,
	[noMerek] [int] NULL,
	[noJenisBarang] [int] NULL,
	[namaBarang] [varchar](200) NULL,
	[letakBarang] [varchar](max) NULL,
	[diskonKe2] [float] NULL,
	[isCanPengali] [bit] NULL,
	[statusBarang] [bit] NULL,
	[statusInput] [bit] NULL,
 CONSTRAINT [PK_tBarang] PRIMARY KEY CLUSTERED 
(
	[noBarang] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tBarangPesanan]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tBarangPesanan](
	[barangPesananId] [int] IDENTITY(1,1) NOT NULL,
	[noBarang] [varchar](20) NULL,
	[noShopHolder] [varchar](20) NULL,
	[jumlah] [float] NULL,
	[tanggalPesanan] [date] NULL,
	[tanggalSudahDipesan] [date] NULL,
	[status] [bit] NULL,
	[keterangan] [varchar](max) NULL,
 CONSTRAINT [PK_tBarangPesanan] PRIMARY KEY CLUSTERED 
(
	[barangPesananId] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tSatuan]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tSatuan](
	[noSatuan] [int] IDENTITY(1,1) NOT NULL,
	[namaSatuan] [varchar](50) NULL,
	[keteranganSatuan] [varchar](300) NULL,
 CONSTRAINT [PK_tSatuan] PRIMARY KEY CLUSTERED 
(
	[noSatuan] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tTransaksi]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tTransaksi](
	[noNota] [varchar](50) NULL,
	[noBarang] [varchar](20) NULL,
	[qty] [float] NULL,
	[harga] [float] NULL,
	[hargaBeli] [float] NULL,
	[idStok] [varchar](20) NULL,
	[tglExpired] [date] NULL,
	[diskon] [float] NULL,
	[diskon2] [float] NULL,
	[potongan] [float] NULL,
	[ppn] [float] NULL,
	[hargaJual] [float] NULL,
	[id] [varchar](60) NULL,
	[qtyTampil] [float] NULL,
	[hargaJualSatuan] [float] NULL,
	[noSatuan] [int] NULL,
	[indeks] [smallint] NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  StoredProcedure [dbo].[Sp_DataPembelian_SesuaiProduk]    Script Date: 11/19/2026 23:49:47 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE Procedure [dbo].[Sp_DataPembelian_SesuaiProduk]
@cari varchar(max), 
@caraBayar varchar(20), 
@status varchar(20),
@awal varchar(30) , 
@akhir varchar(30),
@statusInput varchar(10),
@jatuhTempo varchar(10)
as Begin  
Create Table #MyDetails2
(
tglPelunasan  datetime, 
[No Nota]  varchar(300), 
PPN  float, 
[Tanggal Nota]  date,  
Keterangan  varchar(max), 
Perusahaan   varchar(200), 
Total  float, 
[Diskon (%)]  float, 
[Potongan Harga]  float, 
[Grand Total]  float,  
[Total Tertanggung]  float, 
[Cara Bayar]   varchar(200), 
[Status]   varchar(200), 
Kasir   varchar(200),  
TanggalJatuhTempo  datetime,
statusInput varchar(10)
)
  Insert into #MyDetails2 
SELECT distinct satu1.tanggal as tglPelunasan, satu.[No Nota], satu.PPN, satu.[Tanggal Nota], satu.Keterangan,  
satu.Perusahaan, satu.Total, satu.[Diskon (%)], satu.[Potongan Harga], satu.[Grand Total],   
case when isnull( satu.[Grand Total] - tiga.totalBayarHutang,0) < 0 then 0 
else isnull( satu.[Grand Total] - tiga.totalBayarHutang,0) end  AS [Total Tertanggung], satu.[Cara Bayar],  
satu.Status, satu.Kasir, satu.tanggalJatuhTempo as TanggalJatuhTempo, satu.statusInput 
FROM 

(SELECT a.noNota AS [No Nota],  
a.tanggalNota AS [Tanggal Nota], a.keterangan AS Keterangan, c.namaPerusahaan AS Perusahaan,  a.totalSebelumDiskon AS Total, 
a.diskon AS [Diskon (%)], a.potongan AS [Potongan Harga],  
a.totalSebelumDiskon - (a.diskon / 100 * a.totalSebelumDiskon + a.potongan) AS [Grand Total],    
CASE WHEN a.isSelesai = 1 THEN 'SELESAI' ELSE 'BELUM' END AS Status, b.namaUser AS Kasir,   
 CASE WHEN a.caraBayar = 1 THEN 'TUNAI' ELSE 'HUTANG' END AS [Cara Bayar],  
 case when c.statusInput = 1 then 'MASUK' else 'TIDAK' end as statusInput,  
 a.tanggalJatuhTempo, isnull(a.PPN,0) as PPN 
 
 FROM tNota AS a  
 INNER JOIN  tUser AS b ON a.noUser = b.noUser  
 INNER JOIN   tShopHolder AS c ON a.noShopHolder = c.noShopHolder  WHERE (a.isPenjualan = 0)) AS satu     
 
 left join (select noNota,max(tanggal) as tanggal from tCicilanHutang group by noNota) as satu1  
 on satu.status='SELESAI' and satu1.noNota = satu.[No Nota]   
 
 INNER JOIN  (SELECT noNota, SUM(qty * harga) AS hargaTotal  FROM tTransaksi AS a  GROUP BY noNota) 
 AS dua ON satu.[No Nota] = dua.noNota   
 
 left join (select noNota, SUM(nilai)as totalBayarHutang from tCicilanHutang group by noNota) as tiga 
 on satu.[No Nota]=tiga.noNota    inner join tTransaksi as empat on satu.[No Nota] = empat.noNota  
 
  inner join tBarang as lima on lima.noBarang = empat.noBarang and 
  (lima.noBarang LIKE '%' + @cari + '%' or lima.namaBarang like'%' + @cari + '%')
   
  DECLARE @MyExecSQL varchar(2000) = 
	'select * from #MyDetails2
	where ([Cara Bayar] LIKE ''%'+@caraBayar+'%'') 
	and  (Status LIKE ''%'+@status+'%'')
	and [Tanggal Nota]>= '''+@awal+'''  
	and [Tanggal Nota]<= '''+@akhir+''' 
	and statusInput LIKE ''%'+@statusInput+'%'' 

			and (
			CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) = 0 
			OR
			(CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) > 0 And (DATEADD(DAY, CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')), TanggalJatuhTempo) >= GETDATE()) and TanggalJatuhTempo <= GETDATE())
			OR
			(CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) < 0 And (DATEADD(DAY, CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')), TanggalJatuhTempo) <= GETDATE()) and TanggalJatuhTempo >= GETDATE())
		)
	order by [Tanggal Nota]	
		';
	EXEC  (@MyExecSQL)
End
GO
/****** Object:  Table [dbo].[tPenghubungSatuan]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tPenghubungSatuan](
	[noPenghubungSatuan] [int] IDENTITY(1,1) NOT NULL,
	[noBarang] [varchar](20) NULL,
	[indeks] [smallint] NULL,
	[noSatuan] [int] NULL,
	[hargaJual] [float] NULL,
	[jumlah] [float] NULL,
	[isDefault] [bit] NOT NULL,
 CONSTRAINT [PK_tPenghubungSatuan] PRIMARY KEY CLUSTERED 
(
	[noPenghubungSatuan] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tPerusahaan]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tPerusahaan](
	[namaPerusahaan] [varchar](200) NULL,
	[alamatPerusahaan] [varchar](max) NULL,
	[kotaPerusahaan] [nchar](100) NULL,
	[noTelponPerusahaan] [varchar](50) NULL,
	[emailPerusahaan] [varchar](300) NULL,
	[rekeningPerusahaan] [varchar](max) NULL,
	[isDiskonMerek] [bit] NULL,
	[stokMinimalTampil] [float] NULL,
	[isPembelianAffectStok] [bit] NULL,
	[batasBulanExpired] [int] NULL,
	[footerText1] [varchar](200) NULL,
	[footerText2] [varchar](200) NULL,
	[batasBulanJatuhTempoHutang] [int] NULL,
	[minimalTukarPoint] [int] NULL,
	[ppn] [float] NULL,
	[isLaporanKedua] [bit] NULL,
	[server] [varchar](max) NULL,
	[messagePenjualan] [varchar](200) NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tPenyesuaian]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tPenyesuaian](
	[noPenyesuaian] [smallint] IDENTITY(1,1) NOT NULL,
	[namaPenyesuaian] [varchar](50) NULL,
 CONSTRAINT [PK_tPenyesuaian] PRIMARY KEY CLUSTERED 
(
	[noPenyesuaian] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  StoredProcedure [dbo].[Sp_DataPembelian_SesuaiTanggalPembayaran]    Script Date: 11/19/2026 23:49:47 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE Procedure [dbo].[Sp_DataPembelian_SesuaiTanggalPembayaran] 
@cari varchar(max), 
@caraBayar varchar(20), 
@status varchar(20),
@awal varchar(30) , 
@akhir varchar(30),
@statusInput varchar(10),
@jatuhTempo varchar(10)
as Begin  
Create Table #MyDetails
(
tglPelunasan  datetime, 
[No Nota]  varchar(300), 
PPN  float, 
[Tanggal Nota]  date,  
Keterangan  varchar(max), 
Perusahaan   varchar(200), 
Total  float, 
[Diskon (%)]  float, 
[Potongan Harga]  float, 
[Grand Total]  float,  
[Total Tertanggung]  float, 
[Cara Bayar]   varchar(200), 
[Status]   varchar(200), 
Kasir   varchar(200),  
TanggalJatuhTempo  datetime,
statusInput varchar(10)
)
  Insert into #MyDetails 
SELECT satu1.tanggal as tglPelunasan, 
satu.[No Nota], 
satu.PPN, 
satu.[Tanggal Nota],  
satu.Keterangan, 
satu.Perusahaan, 
satu.Total, 
satu.[Diskon (%)], 
satu.[Potongan Harga], 
satu.[Grand Total],  
case when isnull( satu.[Grand Total] - empat.totalBayarHutang,0) < 0 
then 0 else isnull( satu.[Grand Total] - empat.totalBayarHutang,0)  
end AS [Total Tertanggung], 
satu.[Cara Bayar], 
satu.Status, 
satu.Kasir, 
satu.tanggalJatuhTempo as TanggalJatuhTempo,
satu.statusInput 
FROM  
(
SELECT a.noNota AS [No Nota], a.tanggalNota AS [Tanggal Nota], a.keterangan AS Keterangan, 
c.namaPerusahaan AS Perusahaan,  a.totalSebelumDiskon AS Total, a.diskon AS [Diskon (%)], 
a.potongan AS [Potongan Harga],  a.totalSebelumDiskon - (a.diskon / 100 * a.totalSebelumDiskon + a.potongan) AS 
[Grand Total],  CASE WHEN a.isSelesai = 1 THEN 'SELESAI' ELSE 'BELUM' END AS Status, b.namaUser AS Kasir,  
CASE WHEN a.caraBayar = 1 THEN 'TUNAI' ELSE 'HUTANG' END AS [Cara Bayar],
 case when c.statusInput = 1 then 'MASUK' else 'TIDAK' end as statusInput, a.tanggalJatuhTempo,  
isnull(a.PPN,0) as PPN  FROM tNota AS a 
INNER JOIN  tUser AS b ON a.noUser = b.noUser 
INNER JOIN  tShopHolder AS c  
ON (a.noShopHolder = c.noShopHolder )  WHERE (a.isPenjualan = 0)) AS satu 

left join (select noNota,max(tanggal) as tanggal  from tCicilanHutang group by noNota
) as satu1 on satu.status='SELESAI' and satu1.noNota = satu.[No Nota]  

INNER JOIN  (SELECT  noNota, SUM(qty * harga) AS hargaTotal  
FROM tTransaksi AS a  GROUP BY noNota) AS dua ON satu.[No Nota] = dua.noNota  
inner join (select * from (select noNota from tCicilanHutang 
where tanggal>=@awal and tanggal<=@akhir ) as hutang 
union select noNota from tNota where caraBayar=1 and tanggalNota>=@awal
and tanggalNota<=@akhir )  as tiga on satu.[No Nota]=tiga.noNota   

left join (select noNota, SUM(nilai)as totalBayarHutang from tCicilanHutang group by noNota)  
as empat on satu.[No Nota]=empat.noNota   
  
  
--seaching kata by kata  
  
Declare @delimiter nvarchar(max) = ' '
Declare @xml as xml
        Select @xml = CAST('<x>' + REPLACE((SELECT REPLACE(@cari,@delimiter,'$$$SSText$$$') AS [*] FOR XML PATH('')),'$$$SSText$$$','</x><x>')+ '</x>' AS XML) 
declare @results varchar(500) =''
IF @cari != ''  
BEGIN
	DECLARE @userData TABLE(
		value varchar(max) NOT NULL
	)

	insert into @userData 
	 Select   '([No Nota] LIKE ''%' + y.value(N'text()[1]', N'nvarchar(MAX)') + 
	 '%'' or Perusahaan  LIKE ''%'+ y.value(N'text()[1]', N'nvarchar(MAX)') + '%'')'  as value 
	FROM @xml.nodes(N'x') as x(y) 

	select @results = coalesce(@results + ' and ', '') +  value
	from @userData
	order by value
END
 
  DECLARE @MyExecSQL varchar(2000) = 
	'select * from #MyDetails
	where 	([Cara Bayar] LIKE ''%'+@caraBayar+'%'') 
	and  (Status LIKE ''%'+@status+'%'')
	and statusInput LIKE ''%'+@statusInput+'%'' 

			and (
			CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) = 0 
			OR
			(CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) > 0 And (DATEADD(DAY, CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')), TanggalJatuhTempo) >= GETDATE()) and TanggalJatuhTempo <= GETDATE())
			OR
			(CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) < 0 And (DATEADD(DAY, CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')), TanggalJatuhTempo) <= GETDATE()) and TanggalJatuhTempo >= GETDATE())
		)
	'+ @results +'
	order by [Tanggal Nota]	
		';
	EXEC  (@MyExecSQL)
End
GO
/****** Object:  StoredProcedure [dbo].[Sp_DataPembelian]    Script Date: 11/19/2026 23:49:47 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE Procedure [dbo].[Sp_DataPembelian] 
@cari varchar(max), 
@caraBayar varchar(20), 
@status varchar(20),
@awal varchar(30) , 
@akhir varchar(30),
@statusInput varchar(10),
@jatuhTempo varchar(10)
as Begin  
Create Table #MyDetails
(
tglPelunasan  datetime, 
[No Nota]  varchar(300), 
PPN  float, 
[Tanggal Nota]  date,  
Keterangan  varchar(max), 
Perusahaan   varchar(200), 
Total  float, 
[Diskon (%)]  float, 
[Potongan Harga]  float, 
[Grand Total]  float,  
[Total Tertanggung]  float, 
[Cara Bayar]   varchar(200), 
[Status]   varchar(200), 
Kasir   varchar(200),  
TanggalJatuhTempo  datetime,
statusInput varchar(10)
)
  Insert into #MyDetails 
SELECT satu1.tanggal as tglPelunasan, 
satu.[No Nota], 
satu.PPN, 
satu.[Tanggal Nota],  
satu.Keterangan, 
satu.Perusahaan, 
satu.Total, 
satu.[Diskon (%)], 
satu.[Potongan Harga], 
satu.[Grand Total],  
case when isnull( satu.[Grand Total] - tiga.totalBayarHutang,0) < 0 
then 0 else isnull( satu.[Grand Total] - tiga.totalBayarHutang,0)  
end AS [Total Tertanggung], 
satu.[Cara Bayar], 
satu.Status, 
satu.Kasir, 
satu.tanggalJatuhTempo as TanggalJatuhTempo,
satu.statusInput 
FROM  
(
SELECT a.noNota AS [No Nota], a.tanggalNota AS [Tanggal Nota], a.keterangan AS Keterangan, 
c.namaPerusahaan AS Perusahaan,  a.totalSebelumDiskon AS Total, a.diskon AS [Diskon (%)], 
a.potongan AS [Potongan Harga],  
a.totalSebelumDiskon - (a.diskon / 100 * a.totalSebelumDiskon + a.potongan) AS [Grand Total],
  CASE WHEN a.isSelesai = 1 THEN 'SELESAI' ELSE 'BELUM' END AS Status, b.namaUser AS Kasir,  
  CASE WHEN a.caraBayar = 1 THEN 'TUNAI' ELSE 'HUTANG' END AS [Cara Bayar], 
  case when c.statusInput = 1 then 'MASUK' else 'TIDAK' end as statusInput, 
  a.tanggalJatuhTempo,  isnull(a.PPN,0) as PPN  FROM tNota AS a 
  INNER JOIN  tUser AS b ON a.noUser = b.noUser 
  INNER JOIN  tShopHolder AS c  ON (a.noShopHolder = c.noShopHolder  )) AS satu 
 
  left join (select noNota,max(tanggal) as tanggal  
  from tCicilanHutang group by noNota) as satu1 on satu.status='SELESAI' and satu1.noNota = satu.[No Nota]  
 
  INNER JOIN  (SELECT  noNota, SUM(qty * harga) AS hargaTotal  FROM tTransaksi AS a  GROUP BY noNota) 
  AS dua ON satu.[No Nota] = dua.noNota  
  
  left join (select noNota, SUM(nilai)
  as totalBayarHutang from tCicilanHutang group by noNota)  as tiga on 
  satu.[No Nota]=tiga.noNota  
  
Declare @delimiter nvarchar(max) = ' '
Declare @xml as xml
        Select @xml = CAST('<x>' + REPLACE((SELECT REPLACE(@cari,@delimiter,'$$$SSText$$$') AS [*] FOR XML PATH('')),'$$$SSText$$$','</x><x>')+ '</x>' AS XML) 
declare @results varchar(500) =''
IF @cari != ''  
BEGIN
	DECLARE @userData TABLE(
		value varchar(max) NOT NULL
	)

	insert into @userData 
	 Select   '([No Nota] LIKE ''%' + y.value(N'text()[1]', N'nvarchar(MAX)') + 
	 '%'' or Perusahaan  LIKE ''%'+ y.value(N'text()[1]', N'nvarchar(MAX)') + '%'')'  as value 
	FROM @xml.nodes(N'x') as x(y) 

	select @results = coalesce(@results + ' and ', '') +  value
	from @userData
	order by value
END
 
  DECLARE @MyExecSQL varchar(2000) = 
	'select * from #MyDetails
	where 	([Cara Bayar] LIKE ''%'+@caraBayar+'%'') 
	and  (Status LIKE ''%'+@status+'%'')
	and [Tanggal Nota]>= '''+@awal+'''  
	and [Tanggal Nota]<= '''+@akhir+''' 
	and statusInput LIKE ''%'+@statusInput+'%'' 

			and (
			CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) = 0 
			OR
			(CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) > 0 And (DATEADD(DAY, CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')), TanggalJatuhTempo) >= GETDATE()) and TanggalJatuhTempo <= GETDATE())
			OR
			(CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')) < 0 And (DATEADD(DAY, CONVERT(INT, CONVERT(VARCHAR(12),'+@jatuhTempo+')), TanggalJatuhTempo) <= GETDATE()) and TanggalJatuhTempo >= GETDATE())
		)
	'+ @results +'
	order by [Tanggal Nota]	
		';
	EXEC  (@MyExecSQL)
End
GO
/****** Object:  Table [dbo].[tSalesman]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tSalesman](
	[salesmanId] [int] IDENTITY(1,1) NOT NULL,
	[salesmanName] [varchar](250) NULL,
	[noHp] [varchar](50) NULL,
	[information] [varchar](max) NULL,
	[noShopHolder] [varchar](20) NULL,
	[status] [bit] NULL,
 CONSTRAINT [PK_tSalesman] PRIMARY KEY CLUSTERED 
(
	[salesmanId] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tSalesmanProduct]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tSalesmanProduct](
	[salesmanId] [int] NULL,
	[noBarang] [varchar](20) NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tTransaksiTemp]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tTransaksiTemp](
	[noNota] [varchar](30) NULL,
	[noBarang] [varchar](20) NULL,
	[qty] [float] NULL,
	[harga] [float] NULL,
	[hargaBeli] [float] NULL,
	[idStok] [varchar](20) NULL,
	[tglExpired] [date] NULL,
	[diskon] [float] NULL,
	[diskon2] [float] NULL,
	[potongan] [float] NULL,
	[ppn] [float] NULL,
	[hargaJual] [float] NULL,
	[id] [varchar](30) NULL,
	[qtyTampil] [float] NULL,
	[hargaJualSatuan] [float] NULL,
	[noSatuan] [int] NULL,
	[indeks] [smallint] NULL,
	[stok] [float] NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tTransaksiOrder]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tTransaksiOrder](
	[noNota] [varchar](30) NULL,
	[noBarang] [varchar](20) NULL,
	[harga] [float] NULL,
	[qty] [float] NULL,
	[id] [varchar](30) NULL,
	[noSatuan] [int] NULL,
	[indeks] [smallint] NULL
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tStokPenyesuaian]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
SET ANSI_PADDING ON
GO
CREATE TABLE [dbo].[tStokPenyesuaian](
	[idStok] [int] IDENTITY(1,1) NOT NULL,
	[tanggalStok] [datetime] NULL,
	[noBarang] [varchar](20) NULL,
	[tglExpired] [date] NULL,
	[noNota] [varchar](30) NULL,
	[jumlah] [float] NULL,
	[harga] [float] NULL,
	[isDitandai] [bit] NULL,
	[noPenyesuaian] [smallint] NULL,
	[noUser] [varchar](20) NULL,
 CONSTRAINT [PK_tStokPenyesuaian] PRIMARY KEY CLUSTERED 
(
	[idStok] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
SET ANSI_PADDING OFF
GO
/****** Object:  Table [dbo].[tDataPengeluaran]    Script Date: 11/19/2026 23:49:48 ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[tDataPengeluaran](
	[noPengeluaran] [int] IDENTITY(1,1) NOT NULL,
	[tanggalPengeluaran] [date] NULL,
	[noJenisPengeluaran] [smallint] NULL,
	[total] [float] NULL,
 CONSTRAINT [PK_tDataPengeluaran] PRIMARY KEY CLUSTERED 
(
	[noPengeluaran] ASC
)WITH (PAD_INDEX  = OFF, STATISTICS_NORECOMPUTE  = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS  = ON, ALLOW_PAGE_LOCKS  = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
/****** Object:  Default [DF_tBarang_noBarang]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tBarang] ADD  CONSTRAINT [DF_tBarang_noBarang]  DEFAULT ((0)) FOR [noBarang]
GO
/****** Object:  Default [DF_tBarang_isCanPengali]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tBarang] ADD  CONSTRAINT [DF_tBarang_isCanPengali]  DEFAULT ((0)) FOR [isCanPengali]
GO
/****** Object:  Default [DF_tDeletedNota_isSyncronized]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tDeletedNota] ADD  CONSTRAINT [DF_tDeletedNota_isSyncronized]  DEFAULT ((0)) FOR [isSyncronized]
GO
/****** Object:  Default [DF_tDeletedStok_isSyncronized]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tDeletedStok] ADD  CONSTRAINT [DF_tDeletedStok_isSyncronized]  DEFAULT ((0)) FOR [isSyncronized]
GO
/****** Object:  Default [DF_tNota_isSyncronized]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tNota] ADD  CONSTRAINT [DF_tNota_isSyncronized]  DEFAULT ((0)) FOR [isSyncronized]
GO
/****** Object:  Default [DF_tPenghubungSatuan_isDefault]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tPenghubungSatuan] ADD  CONSTRAINT [DF_tPenghubungSatuan_isDefault]  DEFAULT ((0)) FOR [isDefault]
GO
/****** Object:  Default [DF_tRetur_isTukarUang]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tRetur] ADD  CONSTRAINT [DF_tRetur_isTukarUang]  DEFAULT ((0)) FOR [isTukarUang]
GO
/****** Object:  Default [DF_tRetur_status]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tRetur] ADD  CONSTRAINT [DF_tRetur_status]  DEFAULT ((0)) FOR [status]
GO
/****** Object:  Default [DF_tShopHolder_point]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tShopHolder] ADD  CONSTRAINT [DF_tShopHolder_point]  DEFAULT ((0)) FOR [point]
GO
/****** Object:  Default [DF_tStok_diskon]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tStok] ADD  CONSTRAINT [DF_tStok_diskon]  DEFAULT ((0)) FOR [diskon]
GO
/****** Object:  Default [DF_tStok_diskon2]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tStok] ADD  CONSTRAINT [DF_tStok_diskon2]  DEFAULT ((0)) FOR [diskon2]
GO
/****** Object:  Default [DF_tStok_isSyncronized]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tStok] ADD  CONSTRAINT [DF_tStok_isSyncronized]  DEFAULT ((0)) FOR [isSyncronized]
GO
/****** Object:  Default [DF_tUser_isSyncronized]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tUser] ADD  CONSTRAINT [DF_tUser_isSyncronized]  DEFAULT ((0)) FOR [isSyncronized]
GO
/****** Object:  ForeignKey [FK_tBarang_tJenisBarang]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tBarang]  WITH CHECK ADD  CONSTRAINT [FK_tBarang_tJenisBarang] FOREIGN KEY([noJenisBarang])
REFERENCES [dbo].[tJenisBarang] ([noJenisBarang])
GO
ALTER TABLE [dbo].[tBarang] CHECK CONSTRAINT [FK_tBarang_tJenisBarang]
GO
/****** Object:  ForeignKey [FK_tBarang_tMerek]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tBarang]  WITH CHECK ADD  CONSTRAINT [FK_tBarang_tMerek] FOREIGN KEY([noMerek])
REFERENCES [dbo].[tMerek] ([noMerek])
GO
ALTER TABLE [dbo].[tBarang] CHECK CONSTRAINT [FK_tBarang_tMerek]
GO
/****** Object:  ForeignKey [FK_tBarangPesanan_tBarang]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tBarangPesanan]  WITH CHECK ADD  CONSTRAINT [FK_tBarangPesanan_tBarang] FOREIGN KEY([noBarang])
REFERENCES [dbo].[tBarang] ([noBarang])
GO
ALTER TABLE [dbo].[tBarangPesanan] CHECK CONSTRAINT [FK_tBarangPesanan_tBarang]
GO
/****** Object:  ForeignKey [FK_tBarangPesanan_tShopHolder]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tBarangPesanan]  WITH CHECK ADD  CONSTRAINT [FK_tBarangPesanan_tShopHolder] FOREIGN KEY([noShopHolder])
REFERENCES [dbo].[tShopHolder] ([noShopHolder])
GO
ALTER TABLE [dbo].[tBarangPesanan] CHECK CONSTRAINT [FK_tBarangPesanan_tShopHolder]
GO
/****** Object:  ForeignKey [FK_tCicilanHutang_tNota]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tCicilanHutang]  WITH CHECK ADD  CONSTRAINT [FK_tCicilanHutang_tNota] FOREIGN KEY([noNota])
REFERENCES [dbo].[tNota] ([noNota])
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[tCicilanHutang] CHECK CONSTRAINT [FK_tCicilanHutang_tNota]
GO
/****** Object:  ForeignKey [FK_tDataPengeluaran_tJenisPengeluaran]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tDataPengeluaran]  WITH CHECK ADD  CONSTRAINT [FK_tDataPengeluaran_tJenisPengeluaran] FOREIGN KEY([noJenisPengeluaran])
REFERENCES [dbo].[tJenisPengeluaran] ([noJenisPengeluaran])
GO
ALTER TABLE [dbo].[tDataPengeluaran] CHECK CONSTRAINT [FK_tDataPengeluaran_tJenisPengeluaran]
GO
/****** Object:  ForeignKey [FK_tKeteranganBatalPenjualan_tJenisKeteranganBatalPenjualan]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tKeteranganBatalPenjualan]  WITH CHECK ADD  CONSTRAINT [FK_tKeteranganBatalPenjualan_tJenisKeteranganBatalPenjualan] FOREIGN KEY([idKeterangan])
REFERENCES [dbo].[tJenisKeteranganBatalPenjualan] ([id])
GO
ALTER TABLE [dbo].[tKeteranganBatalPenjualan] CHECK CONSTRAINT [FK_tKeteranganBatalPenjualan_tJenisKeteranganBatalPenjualan]
GO
/****** Object:  ForeignKey [FK_tKeteranganBatalPenjualan_tUser]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tKeteranganBatalPenjualan]  WITH CHECK ADD  CONSTRAINT [FK_tKeteranganBatalPenjualan_tUser] FOREIGN KEY([noUser])
REFERENCES [dbo].[tUser] ([noUser])
GO
ALTER TABLE [dbo].[tKeteranganBatalPenjualan] CHECK CONSTRAINT [FK_tKeteranganBatalPenjualan_tUser]
GO
/****** Object:  ForeignKey [FK_tNota_tCaraBayarTransaksi]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tNota]  WITH CHECK ADD  CONSTRAINT [FK_tNota_tCaraBayarTransaksi] FOREIGN KEY([caraBayar])
REFERENCES [dbo].[tCaraBayarTransaksi] ([noCaraBayar])
GO
ALTER TABLE [dbo].[tNota] CHECK CONSTRAINT [FK_tNota_tCaraBayarTransaksi]
GO
/****** Object:  ForeignKey [FK_tNota_tShopHolder]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tNota]  WITH CHECK ADD  CONSTRAINT [FK_tNota_tShopHolder] FOREIGN KEY([noShopHolder])
REFERENCES [dbo].[tShopHolder] ([noShopHolder])
GO
ALTER TABLE [dbo].[tNota] CHECK CONSTRAINT [FK_tNota_tShopHolder]
GO
/****** Object:  ForeignKey [FK_tNota_tUser]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tNota]  WITH CHECK ADD  CONSTRAINT [FK_tNota_tUser] FOREIGN KEY([noUser])
REFERENCES [dbo].[tUser] ([noUser])
GO
ALTER TABLE [dbo].[tNota] CHECK CONSTRAINT [FK_tNota_tUser]
GO
/****** Object:  ForeignKey [FK_tPenghubungSatuan_tBarang]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tPenghubungSatuan]  WITH CHECK ADD  CONSTRAINT [FK_tPenghubungSatuan_tBarang] FOREIGN KEY([noBarang])
REFERENCES [dbo].[tBarang] ([noBarang])
GO
ALTER TABLE [dbo].[tPenghubungSatuan] CHECK CONSTRAINT [FK_tPenghubungSatuan_tBarang]
GO
/****** Object:  ForeignKey [FK_tPenghubungSatuan_tSatuan]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tPenghubungSatuan]  WITH CHECK ADD  CONSTRAINT [FK_tPenghubungSatuan_tSatuan] FOREIGN KEY([noSatuan])
REFERENCES [dbo].[tSatuan] ([noSatuan])
GO
ALTER TABLE [dbo].[tPenghubungSatuan] CHECK CONSTRAINT [FK_tPenghubungSatuan_tSatuan]
GO
/****** Object:  ForeignKey [FK_tRetur_tNota]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tRetur]  WITH CHECK ADD  CONSTRAINT [FK_tRetur_tNota] FOREIGN KEY([noNota])
REFERENCES [dbo].[tNota] ([noNota])
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[tRetur] CHECK CONSTRAINT [FK_tRetur_tNota]
GO
/****** Object:  ForeignKey [FK_tRincianRetur_tRetur1]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tRincianRetur]  WITH CHECK ADD  CONSTRAINT [FK_tRincianRetur_tRetur1] FOREIGN KEY([noRetur])
REFERENCES [dbo].[tRetur] ([noRetur])
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[tRincianRetur] CHECK CONSTRAINT [FK_tRincianRetur_tRetur1]
GO
/****** Object:  ForeignKey [FK_tSalesman_tShopHolder]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tSalesman]  WITH CHECK ADD  CONSTRAINT [FK_tSalesman_tShopHolder] FOREIGN KEY([noShopHolder])
REFERENCES [dbo].[tShopHolder] ([noShopHolder])
GO
ALTER TABLE [dbo].[tSalesman] CHECK CONSTRAINT [FK_tSalesman_tShopHolder]
GO
/****** Object:  ForeignKey [FK_tSalesmanProduct_tBarang]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tSalesmanProduct]  WITH CHECK ADD  CONSTRAINT [FK_tSalesmanProduct_tBarang] FOREIGN KEY([noBarang])
REFERENCES [dbo].[tBarang] ([noBarang])
GO
ALTER TABLE [dbo].[tSalesmanProduct] CHECK CONSTRAINT [FK_tSalesmanProduct_tBarang]
GO
/****** Object:  ForeignKey [FK_tSalesmanProduct_tSalesman]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tSalesmanProduct]  WITH CHECK ADD  CONSTRAINT [FK_tSalesmanProduct_tSalesman] FOREIGN KEY([salesmanId])
REFERENCES [dbo].[tSalesman] ([salesmanId])
GO
ALTER TABLE [dbo].[tSalesmanProduct] CHECK CONSTRAINT [FK_tSalesmanProduct_tSalesman]
GO
/****** Object:  ForeignKey [FK_tStok_tBarang]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tStok]  WITH CHECK ADD  CONSTRAINT [FK_tStok_tBarang] FOREIGN KEY([noBarang])
REFERENCES [dbo].[tBarang] ([noBarang])
GO
ALTER TABLE [dbo].[tStok] CHECK CONSTRAINT [FK_tStok_tBarang]
GO
/****** Object:  ForeignKey [FK_tStokPenyesuaian_tPenyesuaian]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tStokPenyesuaian]  WITH CHECK ADD  CONSTRAINT [FK_tStokPenyesuaian_tPenyesuaian] FOREIGN KEY([noPenyesuaian])
REFERENCES [dbo].[tPenyesuaian] ([noPenyesuaian])
GO
ALTER TABLE [dbo].[tStokPenyesuaian] CHECK CONSTRAINT [FK_tStokPenyesuaian_tPenyesuaian]
GO
/****** Object:  ForeignKey [FK_tTransaksi_tNota]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tTransaksi]  WITH CHECK ADD  CONSTRAINT [FK_tTransaksi_tNota] FOREIGN KEY([noNota])
REFERENCES [dbo].[tNota] ([noNota])
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[tTransaksi] CHECK CONSTRAINT [FK_tTransaksi_tNota]
GO
/****** Object:  ForeignKey [FK_tTransaksi_tSatuan]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tTransaksi]  WITH CHECK ADD  CONSTRAINT [FK_tTransaksi_tSatuan] FOREIGN KEY([noSatuan])
REFERENCES [dbo].[tSatuan] ([noSatuan])
GO
ALTER TABLE [dbo].[tTransaksi] CHECK CONSTRAINT [FK_tTransaksi_tSatuan]
GO
/****** Object:  ForeignKey [FK_tTransaksiOrder_tNotaOrder]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tTransaksiOrder]  WITH CHECK ADD  CONSTRAINT [FK_tTransaksiOrder_tNotaOrder] FOREIGN KEY([noNota])
REFERENCES [dbo].[tNotaOrder] ([noNota])
ON UPDATE CASCADE
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[tTransaksiOrder] CHECK CONSTRAINT [FK_tTransaksiOrder_tNotaOrder]
GO
/****** Object:  ForeignKey [FK_tTransaksiTemp_tNotaTemp]    Script Date: 11/19/2026 23:49:48 ******/
ALTER TABLE [dbo].[tTransaksiTemp]  WITH CHECK ADD  CONSTRAINT [FK_tTransaksiTemp_tNotaTemp] FOREIGN KEY([noNota])
REFERENCES [dbo].[tNotaTemp] ([noNota])
ON UPDATE CASCADE
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[tTransaksiTemp] CHECK CONSTRAINT [FK_tTransaksiTemp_tNotaTemp]
GO
